"""Exports rubert-tiny2's masked-LM head as a small ONNX scorer for the paronym check.

The graph takes a batch of sentences, each with one masked position and the token that
belongs there, and returns that token's log-probability: exactly what a pseudo-log-likelihood
needs, without materialising logits over the 83 828-word vocabulary for every position
(for a 30-token sentence that would be ~300 MB per call).

    python ai/scripts/export_paronym_mlm.py [--quantize]

Writes models/writelite-paronym/{model.onnx,vocab.txt,paronym.json}.
"""
import argparse, json, shutil
from pathlib import Path

import torch
from transformers import AutoModelForMaskedLM

ROOT = Path(__file__).resolve().parents[2]
SOURCE = ROOT / "ai" / "models" / "rubert-tiny2"
OUT = ROOT / "models" / "writelite-paronym"


class MaskedTokenScorer(torch.nn.Module):
    def __init__(self, mlm):
        super().__init__()
        self.bert = mlm.bert
        self.head = mlm.cls

    def forward(self, input_ids, attention_mask, positions, targets):
        hidden = self.bert(input_ids=input_ids, attention_mask=attention_mask).last_hidden_state
        rows = torch.arange(hidden.shape[0])
        picked = hidden[rows, positions]                      # [B, H]
        logits = self.head(picked.unsqueeze(1)).squeeze(1)    # [B, V]
        logp = torch.log_softmax(logits, dim=-1)
        return logp[rows, targets]                            # [B]


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--quantize", action="store_true")
    args = parser.parse_args()

    OUT.mkdir(parents=True, exist_ok=True)
    mlm = AutoModelForMaskedLM.from_pretrained(SOURCE)
    mlm.eval()
    scorer = MaskedTokenScorer(mlm)
    ids = torch.tensor([[2, 100, 4, 200, 3], [2, 100, 101, 4, 3]])
    mask = torch.ones_like(ids)
    positions = torch.tensor([2, 3])
    targets = torch.tensor([150, 160])
    fp32 = OUT / "model.fp32.onnx"
    torch.onnx.export(
        scorer, (ids, mask, positions, targets), str(fp32),
        input_names=["input_ids", "attention_mask", "positions", "targets"],
        output_names=["log_prob"],
        dynamic_axes={"input_ids": {0: "batch", 1: "seq"}, "attention_mask": {0: "batch", 1: "seq"},
                      "positions": {0: "batch"}, "targets": {0: "batch"}, "log_prob": {0: "batch"}},
        opset_version=17, dynamo=False)

    final = OUT / "model.onnx"
    if args.quantize:
        from onnxruntime.quantization import quantize_dynamic, QuantType
        quantize_dynamic(str(fp32), str(final), weight_type=QuantType.QInt8)
        fp32.unlink()
    else:
        fp32.replace(final)

    shutil.copy(SOURCE / "vocab.txt", OUT / "vocab.txt")
    (OUT / "paronym.json").write_text(json.dumps({
        "version": "writelite-paronym-mlm-1",
        "base": "cointegrated/rubert-tiny2 (MIT)",
        "lowercase": False,
        "maxLength": 64,
        "quantized": bool(args.quantize),
    }, ensure_ascii=False, indent=2), encoding="utf-8")
    print("wrote", final, final.stat().st_size)


if __name__ == "__main__":
    main()
