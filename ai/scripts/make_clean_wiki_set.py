"""Builds ai/data/benchmark/ru_clean_wiki_v1.jsonl: correct Russian from Wiktionary usage examples.

The frozen corpus has 277 clean sentences — too few to see how often a rule misfires on ordinary
correct prose. Wiktionary's usage examples are edited, published Russian across every register,
so any finding on them is a false positive by construction (modulo the odd typo in a quote).
Sentences are taken whole, 5–25 words, Cyrillic, without quotes-in-quotes or ellipses that mark
an excerpt cut mid-clause, sampled deterministically.

Run:  python -I ai/scripts/make_clean_wiki_set.py [count]
"""
from __future__ import annotations

import io
import json
import os
import random
import re
import sys

SOURCE = os.path.join("ai", "data", "lexical", "ru-wiktionary-20260801.jsonl")
OUT = os.path.join("ai", "data", "benchmark", "ru_clean_wiki_v1.jsonl")
SENTENCE = re.compile(r"[^.!?…]+[.!?]")


def candidates():
    with io.open(SOURCE, encoding="utf-8") as handle:
        for line in handle:
            entry = json.loads(line)
            for definition in entry.get("definitions") or []:
                for example in definition.get("examples") or []:
                    for match in SENTENCE.finditer(example):
                        s = match.group(0).strip()
                        words = s.split()
                        if not 5 <= len(words) <= 25:
                            continue
                        if not s[0].isupper() or not re.search("[а-яё]", s):
                            continue
                        if re.search(r"[A-Za-z0-9\[\]{}<>|/\\_=+*#@~^]|…|\.\.|«[^»]*$|—\s*$", s):
                            continue
                        if re.search(r"[ѣіѳѵ]", s, re.I):
                            continue
                        yield s


def main() -> int:
    count = int(sys.argv[1]) if len(sys.argv) > 1 else 3000
    pool = sorted(set(candidates()))
    random.Random(20261208).shuffle(pool)
    chosen = pool[:count]
    with io.open(OUT, "w", encoding="utf-8", newline="\n") as handle:
        for i, s in enumerate(chosen, start=1):
            handle.write(json.dumps({"id": f"wiki-clean-{i:05d}", "category": "clean", "source": s,
                                     "target": s, "errors": [], "must_not_change": []}, ensure_ascii=False) + "\n")
    print(f"{OUT}: {len(chosen)} sentences from {len(pool)} candidates")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
