using System.Diagnostics;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace WriteLite.AI.Local;

/// <summary>
/// How natural a Russian sentence reads to a small masked language model: its
/// pseudo-log-likelihood — every token masked in turn and the log-probability of the token
/// that is actually there, summed.
/// </summary>
/// <remarks>
/// <para>Used to tell paronyms apart. «кампания» and «компания» are both words, and nothing
/// but the sentence says which one was meant; a masked LM that has read a great deal of
/// Russian prefers «предвыборная кампания» by a wide margin. Two variants of one sentence that
/// differ in a single word are scored and compared; the difference is the evidence.</para>
///
/// <para>The model is rubert-tiny2 (MIT, 29 M parameters, three layers) exported by
/// <c>ai/scripts/export_paronym_mlm.py</c> so that the graph takes the masked position and the
/// expected token and returns one number per row. Materialising the full vocabulary of logits
/// for every masked position would cost hundreds of megabytes per sentence.</para>
/// </remarks>
public sealed class MaskedLanguageScorer : IDisposable
{
    private readonly InferenceSession _session;
    private readonly WordPieceTokenizer _tokenizer;
    private readonly object _gate = new();
    private bool _disposed;

    private MaskedLanguageScorer(InferenceSession session, WordPieceTokenizer tokenizer, int maxLength, string version, TimeSpan loadTime)
    {
        _session = session;
        _tokenizer = tokenizer;
        MaxLength = maxLength;
        Version = version;
        LoadTime = loadTime;
    }

    /// <summary>Tokens per sentence, including the two special ones. Longer text is cut.</summary>
    public int MaxLength { get; }

    public string Version { get; }

    public TimeSpan LoadTime { get; }

    public static string DefaultDirectory => Path.Combine(AppContext.BaseDirectory, "models", "writelite-paronym");

    /// <summary>The scorer, or null when the model is not deployed or cannot be opened.</summary>
    public static MaskedLanguageScorer? TryLoad(string? directory = null)
    {
        var watch = Stopwatch.StartNew();
        directory ??= DefaultDirectory;
        var modelPath = Path.Combine(directory, "model.onnx");
        var vocabPath = Path.Combine(directory, "vocab.txt");
        if (!File.Exists(modelPath) || !File.Exists(vocabPath)) return null;

        try
        {
            var maxLength = 64;
            var version = "paronym-unknown";
            var lowercase = false;
            var configPath = Path.Combine(directory, "paronym.json");
            if (File.Exists(configPath))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(configPath));
                var root = document.RootElement;
                if (root.TryGetProperty("maxLength", out var m) && m.TryGetInt32(out var value)) maxLength = value;
                if (root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String) version = v.GetString() ?? version;
                if (root.TryGetProperty("lowercase", out var l) && l.ValueKind is JsonValueKind.True or JsonValueKind.False) lowercase = l.GetBoolean();
            }

            var tokenizer = WordPieceTokenizer.LoadFromVocabFile(vocabPath, lowercase);
            if (tokenizer is null) return null;

            var options = new SessionOptions
            {
                IntraOpNumThreads = 1,
                InterOpNumThreads = 1,
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            };
            var session = new InferenceSession(modelPath, options);
            var names = session.InputMetadata.Keys.ToHashSet(StringComparer.Ordinal);
            if (!names.SetEquals(["input_ids", "attention_mask", "positions", "targets"]))
            {
                session.Dispose();
                return null;
            }

            return new MaskedLanguageScorer(session, tokenizer, maxLength, version, watch.Elapsed);
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or IOException or JsonException or PlatformNotSupportedException or DllNotFoundException)
        {
            return null;
        }
    }

    /// <summary>The pseudo-log-likelihood of each sentence, in one model call.</summary>
    public double[] Score(IReadOnlyList<string> sentences)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var encoded = sentences.Select(s => Tokens(s)).ToList();
        var rows = encoded.Sum(ids => Math.Max(0, ids.Length - 2));
        var scores = new double[sentences.Count];
        if (rows == 0) return scores;

        var width = encoded.Max(ids => ids.Length);
        var inputIds = new DenseTensor<long>([rows, width]);
        var attention = new DenseTensor<long>([rows, width]);
        var positions = new DenseTensor<long>([rows]);
        var targets = new DenseTensor<long>([rows]);
        var owner = new int[rows];

        var row = 0;
        for (var s = 0; s < encoded.Count; s++)
        {
            var ids = encoded[s];
            for (var masked = 1; masked < ids.Length - 1; masked++)
            {
                for (var t = 0; t < width; t++)
                {
                    if (t < ids.Length)
                    {
                        inputIds[row, t] = t == masked ? _tokenizer.MaskId : ids[t];
                        attention[row, t] = 1;
                    }
                    else
                    {
                        inputIds[row, t] = _tokenizer.PadId;
                    }
                }

                positions[row] = masked;
                targets[row] = ids[masked];
                owner[row] = s;
                row++;
            }
        }

        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input_ids", inputIds),
            NamedOnnxValue.CreateFromTensor("attention_mask", attention),
            NamedOnnxValue.CreateFromTensor("positions", positions),
            NamedOnnxValue.CreateFromTensor("targets", targets),
        };

        // One session, one caller at a time: the analyzers run in parallel lanes.
        lock (_gate)
        {
            using var results = _session.Run(inputs);
            var output = results.First().AsTensor<float>();
            for (var r = 0; r < rows; r++)
            {
                scores[owner[r]] += output[r];
            }
        }

        return scores;
    }

    /// <summary>
    /// How well each candidate continues <paramref name="context"/>: the summed log-probability
    /// of the candidate's own tokens, each masked in turn, with only the left context visible.
    /// </summary>
    /// <remarks>
    /// Used by word prediction to choose, among the words that start with what was typed, the
    /// one that fits the sentence — «Мы провели встр» → «встречу», not the more frequent
    /// «встреча». <paramref name="context"/> must end where the candidate begins (after a space
    /// or punctuation), so its tokens are a prefix of the context-plus-candidate tokens.
    /// </remarks>
    public double[] ScoreContinuations(string context, IReadOnlyList<string> candidates)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var scores = new double[candidates.Count];
        if (candidates.Count == 0) return scores;

        // The tail of the context only: the window keeps the start of a text and would drop
        // exactly the words next to the candidate.
        if (context.Length > ContextChars)
        {
            var cut = context.IndexOf(' ', context.Length - ContextChars);
            context = cut < 0 ? context[^ContextChars..] : context[(cut + 1)..];
        }

        var contextTokens = Tokens(context).Length - 1; // without [SEP]
        var encoded = candidates.Select(c => Tokens(context + c)).ToList();
        var rows = encoded.Sum(ids => Math.Max(0, ids.Length - 1 - contextTokens));
        if (rows == 0) return scores;

        var width = encoded.Max(ids => ids.Length);
        var inputIds = new DenseTensor<long>([rows, width]);
        var attention = new DenseTensor<long>([rows, width]);
        var positions = new DenseTensor<long>([rows]);
        var targets = new DenseTensor<long>([rows]);
        var owner = new int[rows];

        var row = 0;
        for (var c = 0; c < encoded.Count; c++)
        {
            var ids = encoded[c];
            for (var masked = contextTokens; masked < ids.Length - 1; masked++)
            {
                for (var t = 0; t < width; t++)
                {
                    if (t < ids.Length)
                    {
                        inputIds[row, t] = t == masked ? _tokenizer.MaskId : ids[t];
                        attention[row, t] = 1;
                    }
                    else
                    {
                        inputIds[row, t] = _tokenizer.PadId;
                    }
                }

                positions[row] = masked;
                targets[row] = ids[masked];
                owner[row] = c;
                row++;
            }
        }

        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input_ids", inputIds),
            NamedOnnxValue.CreateFromTensor("attention_mask", attention),
            NamedOnnxValue.CreateFromTensor("positions", positions),
            NamedOnnxValue.CreateFromTensor("targets", targets),
        };

        lock (_gate)
        {
            using var results = _session.Run(inputs);
            var output = results.First().AsTensor<float>();
            for (var r = 0; r < rows; r++) scores[owner[r]] += output[r];
        }

        return scores;
    }

    /// <summary>Left context kept for <see cref="ScoreContinuations"/>, in characters.</summary>
    private const int ContextChars = 160;

    /// <summary>The scorer shared by the paronym check and word prediction: one model in memory.</summary>
    public static MaskedLanguageScorer? Shared => SharedInstance.Value;

    private static readonly Lazy<MaskedLanguageScorer?> SharedInstance =
        new(() => TryLoad(), LazyThreadSafetyMode.ExecutionAndPublication);

    private int[] Tokens(string sentence)
    {
        var encoding = _tokenizer.Encode(sentence, MaxLength);
        var length = encoding.AttentionMask.Count(a => a == 1);
        return encoding.InputIds[..length];
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _session.Dispose();
    }
}
