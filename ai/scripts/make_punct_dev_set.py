"""Builds ai/data/benchmark/ru_punct_dev_v1.jsonl, the development set for clause-boundary commas.

The frozen corpus has 30 punctuation items. This set is written separately, in the same format,
with an error sentence for every boundary the rules claim to find and a clean trap for every way
each rule could misfire: a name that is the subject, a subordinate clause in subject position, a
relative clause already punctuated, a single clause with an inverted subject.

Run:  python -I ai/scripts/make_punct_dev_set.py
"""
from __future__ import annotations

import io
import json
import os

ERRORS = [
    # fronted subordinate clause
    ("Когда мы вышли из дома начался дождь.", [("дома начался", "дома, начался")]),
    ("Если ты устал отдохни немного.", [("устал отдохни", "устал, отдохни")]),
    ("Хотя он старался у него ничего не получилось.", [("старался у", "старался, у")]),
    ("Пока мама готовила ужин дети смотрели мультфильмы.", [("ужин дети", "ужин, дети")]),
    ("Когда начнётся фильм я выключу свет.", [("фильм я", "фильм, я")]),
    ("Если завтра будет дождь мы останемся дома.", [("дождь мы", "дождь, мы")]),
    ("Так как поезд опоздал мы пропустили встречу.", [("опоздал мы", "опоздал, мы")]),
    ("Как только закончишь работу позвони мне.", [("работу позвони", "работу, позвони")]),
    # relative clause
    ("Дом в котором мы живём очень старый.", [("Дом в", "Дом, в"), ("живём очень", "живём, очень")]),
    ("Я нашёл ключ который потерял вчера.", [("ключ который", "ключ, который")]),
    ("Фильм который мы смотрели был скучным.", [("Фильм который", "Фильм, который"), ("смотрели был", "смотрели, был")]),
    ("Это та книга о которой я рассказывал.", [("книга о", "книга, о")]),
    ("Девушка которая сидит у окна моя сестра.", [("Девушка которая", "Девушка, которая")]),
    # clauses without a conjunction
    ("Солнце село стало прохладно.", []),
    ("Дождь кончился дети побежали гулять.", [("кончился дети", "кончился, дети")]),
    ("Зима прошла весна вступила в свои права.", [("прошла весна", "прошла, весна")]),
    ("Брат учится в школе сестра работает в банке.", [("школе сестра", "школе, сестра")]),
    ("Мама сказала она придёт поздно.", [("сказала она", "сказала, она")]),
    ("Я думаю он прав.", [("думаю он", "думаю, он")]),
    # address and «пожалуйста»
    ("Маша закрой окно.", [("Маша закрой", "Маша, закрой")]),
    ("Анна Сергеевна вы не видели мой телефон?", [("Сергеевна вы", "Сергеевна, вы")]),
    ("Дай пожалуйста ручку.", [("Дай пожалуйста ручку", "Дай, пожалуйста, ручку")]),
    ("Пожалуйста закройте дверь.", [("Пожалуйста закройте", "Пожалуйста, закройте")]),
    ("Саша помоги мне донести сумки.", [("Саша помоги", "Саша, помоги")]),
]

CLEAN = [
    "Витя принёс стул из кухни.",
    "Маша закрыла окно.",
    "Анна Сергеевна пришла рано.",
    "Когда придёт мама, неизвестно.",
    "Если что, звони.",
    "Когда он пришёл, было уже поздно.",
    "Я не знаю, когда он вернётся.",
    "Мама сказала, что придёт поздно.",
    "Дом, в котором мы живём, очень старый.",
    "Я нашёл ключ, который потерял вчера.",
    "Солнце село, и стало прохладно.",
    "Дождь кончился, дети побежали гулять.",
    "Вчера к нам приходила соседка.",
    "В комнату вошла мама.",
    "На столе лежала книга.",
    "Мой брат учится в школе.",
    "Он сказал это громко.",
    "Скоро придёт весна.",
    "Пожалуйста.",
    "Спасибо, пожалуйста, не за что.",
    "Дети играли во дворе весь день.",
    "Учитель объяснил задачу ученикам.",
    "Пока он работал, мы ждали.",
    "Хотя бы позвони.",
    "Если бы я знал!",
    "Как только он ушёл, все замолчали.",
    "Утром мама варила кашу.",
    "Мы гуляли в парке до вечера.",
    "Это книга, о которой я рассказывал.",
    "Каждый день он бегает в парке.",
    "Он знает, кто это сделал.",
    "Мы видели, как птицы улетают на юг.",
    "Позвони мне, когда освободишься.",
    "Брат и сестра учатся в одной школе.",
    "Я думаю о тебе.",
    "Мама пошла в магазин за хлебом.",
    "Соседи сделали ремонт в квартире.",
    "Наташа пишет письмо бабушке.",
    "Ребята, тише!",
    "Он долго смотрел в окно.",
]


def main() -> int:
    out = os.path.join("ai", "data", "benchmark", "ru_punct_dev_v1.jsonl")
    lines = []
    n = 0
    for source, fixes in ERRORS:
        if not fixes:
            continue
        n += 1
        errors = []
        cursor = 0
        for original, replacement in fixes:
            start = source.index(original, cursor)
            errors.append({"start": start, "end": start + len(original), "original": original,
                           "replacement": replacement, "type": "comma_missing"})
            cursor = start + len(original)
        target = source
        for e in sorted(errors, key=lambda e: e["start"], reverse=True):
            target = target[:e["start"]] + e["replacement"] + target[e["end"]:]
        lines.append({"id": f"punctdev-{n:03d}", "category": "punctuation", "source": source,
                      "target": target, "errors": errors, "must_not_change": []})
    for k, source in enumerate(CLEAN, start=1):
        lines.append({"id": f"punctdev-clean-{k:03d}", "category": "clean", "source": source,
                      "target": source, "errors": [], "must_not_change": []})
    with io.open(out, "w", encoding="utf-8", newline="\n") as handle:
        for item in lines:
            handle.write(json.dumps(item, ensure_ascii=False) + "\n")
    print(f"{out}: {n} error items, {len(CLEAN)} clean items")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
