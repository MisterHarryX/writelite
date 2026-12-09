"""Builds ai/data/benchmark/en_dev_v1.jsonl — the English measurement set.

Why it exists: until December 2026 the only English check was 20 lines in
benchmarks/orthography/english.tsv that nothing ran, so there was no number for
"how good is WriteLite at English". This set gives one, in the same schema as the
Russian dev sets so langbench reads it unchanged.

What is in it (deterministic, seed 2026):
  * clean    — 120 everyday sentences written for this set; nothing may change.
  * spelling — one planted typo per clean sentence (swap, drop, double, neighbour key),
               only where the typo is NOT itself an en_US word.
  * grammar  — hand-written pairs for the errors people actually make: a/an,
               subject-verb agreement, its/it's, your/you're, their/there, then/than,
               missing apostrophes, lower-case «i», doubled words.

Limits, stated so nobody reads more into the number than it holds: the sentences are
short and written for the set, and the typo generator is synthetic. It measures the
checker on ordinary messages, not on long or literary prose.

    python ai/scripts/make_en_dev_set.py
"""
import io
import json
import os
import random
import re

OUT = os.path.join("ai", "data", "benchmark", "en_dev_v1.jsonl")
DIC = os.path.join("resources", "spelling", "hunspell", "en_US.dic")

CLEAN = [
    "I will send you the report tomorrow morning.",
    "Could you please check the attached document?",
    "We are meeting at the office at ten o'clock.",
    "The weather has been surprisingly warm this week.",
    "Thank you for your quick reply.",
    "She is working on a new project for the company.",
    "Let me know if you need anything else.",
    "Our team finished the presentation yesterday.",
    "The train was delayed because of the snow.",
    "He always drinks coffee before breakfast.",
    "I think we should discuss this tomorrow.",
    "The museum is closed on Mondays.",
    "My sister lives in a small village near the river.",
    "Please remember to bring your passport.",
    "The children were playing in the garden.",
    "We need to book the tickets before Friday.",
    "This restaurant serves excellent seafood.",
    "I have already read that book twice.",
    "The manager approved the new budget.",
    "They are planning a trip to the mountains.",
    "Can you recommend a good dentist?",
    "The meeting has been moved to Thursday.",
    "Our neighbours adopted a beautiful puppy.",
    "I forgot my umbrella at the station.",
    "The software update fixed several problems.",
    "We should leave early to avoid traffic.",
    "Her answer was clear and convincing.",
    "The library has thousands of old newspapers.",
    "I would like to order a large pizza.",
    "The students asked many interesting questions.",
    "He repaired the bicycle without any help.",
    "Please turn off the lights when you leave.",
    "The company opened a new branch in London.",
    "My computer is running very slowly today.",
    "We celebrated her birthday at home.",
    "The doctor told him to rest for a week.",
    "I am looking forward to seeing you again.",
    "This question is more difficult than it looks.",
    "The kitchen smells of fresh bread.",
    "Our flight arrives at midnight.",
    "She speaks three languages fluently.",
    "The price includes breakfast and dinner.",
    "I usually walk to work when it is sunny.",
    "The concert was cancelled at the last minute.",
    "He wrote a long letter to his grandmother.",
    "We have enough time to finish the task.",
    "The new teacher is very patient with the students.",
    "Please send me the final version of the contract.",
    "The shop around the corner sells fresh vegetables.",
    "I could not find my keys this morning.",
    "The river flows through the centre of the city.",
    "Everyone enjoyed the film last night.",
    "The printer on the second floor is broken again.",
    "We are going to paint the bedroom blue.",
    "She explained the problem in simple words.",
    "The hotel offers a free shuttle to the airport.",
    "My brother is studying engineering at university.",
    "The results of the survey were encouraging.",
    "I need to buy milk and eggs on the way home.",
    "The guests arrived earlier than we expected.",
    "This chair is surprisingly comfortable.",
    "He answered every question correctly.",
    "The festival attracts visitors from many countries.",
    "Please keep the door closed.",
    "Our cat sleeps on the windowsill all afternoon.",
    "The lecture starts in fifteen minutes.",
    "I have never seen such a beautiful sunset.",
    "They moved to a bigger apartment last year.",
    "The bank will be closed during the holidays.",
    "She bought a red dress for the wedding.",
    "We should ask the client for more details.",
    "The road to the village is narrow and steep.",
    "My phone battery is almost empty.",
    "The kids built a snowman in the yard.",
    "This recipe needs two cups of flour.",
    "He has worked here for almost ten years.",
    "The bus stop is next to the pharmacy.",
    "I appreciate your help with the move.",
    "The garden looks wonderful in spring.",
    "We discussed the plan during lunch.",
    "The store opens at nine in the morning.",
    "She forgot to water the plants.",
    "The engineer checked every detail twice.",
    "I prefer tea without sugar.",
    "The report contains several important tables.",
    "Our grandparents visit us every summer.",
    "The parking lot was completely full.",
    "He promised to call me after the meeting.",
    "The view from the balcony is amazing.",
    "Please write your name at the top of the page.",
    "The baby finally fell asleep.",
    "We met an old friend at the market.",
    "The project deadline is next Wednesday.",
    "I left the documents on your desk.",
    "The audience applauded for several minutes.",
    "She carefully folded the letter and sealed the envelope.",
    "The water in the lake was cold and clear.",
    "They decided to stay at home because of the rain.",
    "My favourite season is autumn.",
    "The lawyer reviewed the agreement carefully.",
    "I will be away until the end of the month.",
    "The kitchen needs a new refrigerator.",
    "He took a photograph of the old bridge.",
    "The exam was easier than I thought.",
    "We are expecting a delivery this afternoon.",
    "The streets were quiet after midnight.",
    "Please confirm your attendance by email.",
    "Our dog loves running on the beach.",
    "The scientist published an important article.",
    "I usually read before going to sleep.",
    "The city council approved the new park.",
    "She thanked everyone for their support.",
    "The coffee machine in the office is broken.",
    "We walked along the coast for hours.",
    "The pilot announced a short delay.",
    "He keeps all his receipts in a folder.",
    "This bakery makes the best croissants in town.",
    "I hope the weather stays nice for the picnic.",
    "The nurse gave the patient some water.",
    "They finished painting the fence on Sunday.",
]

# (wrong, right, type). Each pair differs in one span; the generator finds it.
GRAMMAR = [
    ("I bought an new laptop yesterday.", "I bought a new laptop yesterday.", "article"),
    ("She is a honest person.", "She is an honest person.", "article"),
    ("We waited for a hour at the station.", "We waited for an hour at the station.", "article"),
    ("He gave me a apple from his garden.", "He gave me an apple from his garden.", "article"),
    ("It was an useful meeting.", "It was a useful meeting.", "article"),
    ("This is an unique opportunity.", "This is a unique opportunity.", "article"),
    ("She wants to become a engineer.", "She wants to become an engineer.", "article"),
    ("He go to school every day.", "He goes to school every day.", "agreement"),
    ("She don't like spicy food.", "She doesn't like spicy food.", "agreement"),
    ("My brother work in a bank.", "My brother works in a bank.", "agreement"),
    ("The children plays in the park.", "The children play in the park.", "agreement"),
    ("They was late for the meeting.", "They were late for the meeting.", "agreement"),
    ("He have a lot of friends.", "He has a lot of friends.", "agreement"),
    ("The list of tasks are on the table.", "The list of tasks is on the table.", "agreement"),
    ("We was very tired after the trip.", "We were very tired after the trip.", "agreement"),
    ("Everyone know the answer.", "Everyone knows the answer.", "agreement"),
    ("It doesn't matter what she say.", "It doesn't matter what she says.", "agreement"),
    ("The company lost it's biggest client.", "The company lost its biggest client.", "its"),
    ("Its raining again today.", "It's raining again today.", "its"),
    ("The dog wagged it's tail.", "The dog wagged its tail.", "its"),
    ("Your welcome to join us.", "You're welcome to join us.", "your"),
    ("I think your right about this.", "I think you're right about this.", "your"),
    ("Is this you're bag?", "Is this your bag?", "your"),
    ("They forgot there tickets at home.", "They forgot their tickets at home.", "their"),
    ("Their going to the cinema tonight.", "They're going to the cinema tonight.", "their"),
    ("I left my book over their.", "I left my book over there.", "their"),
    ("She is taller then her brother.", "She is taller than her brother.", "than"),
    ("This is better then nothing.", "This is better than nothing.", "than"),
    ("We had dinner and than went for a walk.", "We had dinner and then went for a walk.", "than"),
    ("I dont know the answer.", "I don't know the answer.", "apostrophe"),
    ("She cant come today.", "She can't come today.", "apostrophe"),
    ("We havent finished yet.", "We haven't finished yet.", "apostrophe"),
    ("He isnt at home right now.", "He isn't at home right now.", "apostrophe"),
    ("I wont be late.", "I won't be late.", "apostrophe"),
    ("They didnt call me back.", "They didn't call me back.", "apostrophe"),
    ("Yesterday i went to the market.", "Yesterday I went to the market.", "capital"),
    ("I think i lost my wallet.", "I think I lost my wallet.", "capital"),
    ("Can i help you with that?", "Can I help you with that?", "capital"),
    ("We visited the the museum on Sunday.", "We visited the museum on Sunday.", "repeat"),
    ("Please send me the file as as soon as possible.", "Please send me the file as soon as possible.", "repeat"),
    ("I have have three brothers.", "I have three brothers.", "repeat"),
    ("He should of called me.", "He should have called me.", "grammar"),
    ("I could of done better.", "I could have done better.", "grammar"),
    ("I am agree with you.", "I agree with you.", "grammar"),
    ("She is more taller than me.", "She is taller than me.", "grammar"),
    ("I have seen him yesterday.", "I saw him yesterday.", "grammar"),
    ("He did not went to work.", "He did not go to work.", "grammar"),
    ("There is many people here.", "There are many people here.", "agreement"),
    ("I look forward to hear from you.", "I look forward to hearing from you.", "grammar"),
    ("Less people came than we expected.", "Fewer people came than we expected.", "grammar"),
    ("Me and him went to the store.", "He and I went to the store.", "grammar"),
    ("I recieved your message.", "I received your message.", "spelling"),
    ("It was a definately good idea.", "It was a definitely good idea.", "spelling"),
    ("We need to seperate the files.", "We need to separate the files.", "spelling"),
    ("The accomodation was excellent.", "The accommodation was excellent.", "spelling"),
    ("I will do it untill Friday.", "I will do it until Friday.", "spelling"),
    ("That is a wierd question.", "That is a weird question.", "spelling"),
    ("She is a very beleivable actress.", "She is a very believable actress.", "spelling"),
    ("The goverment announced new rules.", "The government announced new rules.", "spelling"),
    ("Tomorow we start early.", "Tomorrow we start early.", "spelling"),
]

NEIGHBOURS = {
    "a": "sq", "b": "vn", "c": "xv", "d": "sf", "e": "wr", "f": "dg", "g": "fh", "h": "gj",
    "i": "uo", "j": "hk", "k": "jl", "l": "k", "m": "n", "n": "bm", "o": "ip", "p": "o",
    "q": "w", "r": "et", "s": "ad", "t": "ry", "u": "yi", "v": "cb", "w": "qe", "x": "zc",
    "y": "tu", "z": "x",
}


def load_dictionary():
    words = set()
    with io.open(DIC, encoding="utf-8", errors="ignore") as handle:
        next(handle, None)
        for line in handle:
            word = line.split("/", 1)[0].strip()
            if word:
                words.add(word.lower())
    return words


def typo(word, rng):
    kinds = ["swap", "drop", "double", "neighbour"]
    rng.shuffle(kinds)
    for kind in kinds:
        i = rng.randrange(1, len(word) - 1)
        if kind == "swap" and word[i] != word[i + 1]:
            return word[:i] + word[i + 1] + word[i] + word[i + 2:]
        if kind == "drop":
            return word[:i] + word[i + 1:]
        if kind == "double":
            return word[:i] + word[i] + word[i:]
        if kind == "neighbour" and word[i] in NEIGHBOURS:
            return word[:i] + rng.choice(NEIGHBOURS[word[i]]) + word[i + 1:]
    return None


def diff_span(wrong, right):
    """Smallest word-aligned span where the two sentences differ."""
    start = 0
    while start < min(len(wrong), len(right)) and wrong[start] == right[start]:
        start += 1
    end_w, end_r = len(wrong), len(right)
    while end_w > start and end_r > start and wrong[end_w - 1] == right[end_r - 1]:
        end_w -= 1
        end_r -= 1
    # widen to word boundaries on both sides
    while start > 0 and wrong[start - 1].isalpha():
        start -= 1
    while end_w < len(wrong) and wrong[end_w].isalpha():
        end_w += 1
        end_r += 1
    return start, end_w, wrong[start:end_w], right[start:end_r]


def main():
    rng = random.Random(2026)
    dictionary = load_dictionary()
    items = []

    for n, sentence in enumerate(CLEAN, 1):
        items.append({
            "id": f"endev-clean-{n:03d}", "category": "clean", "language": "en",
            "source": sentence, "target": sentence, "errors": [], "must_not_change": [],
        })

    planted = 0
    for n, sentence in enumerate(CLEAN, 1):
        candidates = [m for m in re.finditer(r"[a-z]{5,}", sentence) if m.group(0) in dictionary]
        rng.shuffle(candidates)
        for match in candidates:
            word = match.group(0)
            bad = typo(word, rng)
            if not bad or bad == word or bad.lower() in dictionary:
                continue
            source = sentence[:match.start()] + bad + sentence[match.end():]
            items.append({
                "id": f"endev-typo-{n:03d}", "category": "spelling", "language": "en",
                "source": source, "target": sentence,
                "errors": [{"start": match.start(), "end": match.start() + len(bad),
                            "original": bad, "replacement": word, "type": "typo"}],
                "must_not_change": [],
            })
            planted += 1
            break

    for n, (wrong, right, kind) in enumerate(GRAMMAR, 1):
        start, end, original, replacement = diff_span(wrong, right)
        assert wrong[start:end] == original
        items.append({
            "id": f"endev-{kind}-{n:03d}", "category": "spelling" if kind == "spelling" else "grammar",
            "language": "en", "source": wrong, "target": right,
            "errors": [{"start": start, "end": end, "original": original,
                        "replacement": replacement, "type": kind}],
            "must_not_change": [],
        })

    with io.open(OUT, "w", encoding="utf-8", newline="\n") as handle:
        for item in items:
            handle.write(json.dumps(item, ensure_ascii=False) + "\n")

    print(f"{OUT}: {len(items)} items — {len(CLEAN)} clean, {planted} planted typos, {len(GRAMMAR)} hand-written errors")


if __name__ == "__main__":
    main()
