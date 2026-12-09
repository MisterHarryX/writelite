"""Cleans the Russian synonym and antonym links of the lexical SQLite pack.

Run by build_lexical_sqlite.py after the packs are loaded; can also be run on an existing
database:  python ai/scripts/refine_sense_links.py resources/lexical/writelight-lexical.db

Why: the Wiktionary links mix every sense of a word and carry the editors' markup. In
December 2026 the word card offered «код» and «параметры» as antonyms of «данные»,
«армян.: ара» and «: подруга» for «друг», and «праздник», «юбилей», «час» as synonyms of
«день». So:

* values are cleaned — stress marks removed, register labels («разг.:», «устар.») stripped,
  links labelled with a language or region («армян.:», «укр.») dropped;
* an antonym is kept only when the dictionary agrees with itself: B lists A back, or A's
  synonym lists B, or B's synonym lists A (or A's synonym). «большой ↔ маленький» passes,
  «данные → код» does not;
* a synonym the dictionary confirms the same way (B lists A, or they share a synonym) is
  ranked first; an unconfirmed one is kept lower, and an unconfirmed partial synonym
  («частичн.:») is dropped;
* a short curated list of the commonest antonym pairs is added, because the agreement rule
  also loses a few classics the source lists only one way («начало → конец»).
"""

from __future__ import annotations

import re
import sqlite3
import sys
from collections import defaultdict

REGISTER = {
    "разг", "устар", "жарг", "фам", "прост", "книжн", "ирон", "шутл", "высок", "спец", "перен",
    "неодобр", "арх", "офиц", "поэт", "презр", "пренебр", "груб", "сниж", "эвф", "рег",
}
PARTIAL = {"частичн", "частичные", "част", "частично"}

# Tokens are separated by required whitespace, so the pattern cannot backtrack
# exponentially on a long value without a colon (the first version did, for minutes).
LABEL = re.compile(r"^\s*[:;,]?\s*([а-яё]+\.?(?:\s+[а-яё]+\.?){0,3})\s*:\s*|^\s*([а-яё]+)\.\s+", re.IGNORECASE)
CYRILLIC_WORD = re.compile(r"^[а-яё][а-яё\- ]*[а-яё]$", re.IGNORECASE)

CONFIRMED_SYNONYM = 0.8
UNCONFIRMED_SYNONYM = 0.5
ANTONYM = 0.85
CURATED = 0.95

CURATED_ANTONYMS = """
начало конец; день ночь; утро вечер; добро зло; друг враг; правда ложь; жизнь смерть; любовь ненависть;
радость грусть; война мир; победа поражение; вход выход; плюс минус; север юг; восток запад; свет тьма;
тепло холод; лето зима; верх низ; успех неудача; прибыль убыток; спрос предложение; вопрос ответ;
большой маленький; хороший плохой; новый старый; молодой старый; высокий низкий; длинный короткий;
широкий узкий; толстый тонкий; быстрый медленный; лёгкий тяжёлый; лёгкий трудный; простой сложный;
весёлый грустный; горячий холодный; тёплый холодный; светлый тёмный; громкий тихий; сильный слабый;
богатый бедный; дорогой дешёвый; чистый грязный; умный глупый; добрый злой; полный пустой;
ранний поздний; первый последний; правый левый; внешний внутренний; главный второстепенный;
известный неизвестный; важный неважный; частый редкий; общий частный; мягкий твёрдый; сухой мокрый;
близкий далёкий; открытый закрытый; живой мёртвый; честный нечестный; трудолюбивый ленивый;
храбрый трусливый; щедрый жадный; вежливый грубый; активный пассивный; положительный отрицательный;
хорошо плохо; быстро медленно; много мало; рано поздно; громко тихо; далеко близко; вверх вниз;
всегда никогда; везде нигде; легко трудно; часто редко; давно недавно; можно нельзя; вперёд назад;
приходить уходить; прийти уйти; входить выходить; войти выйти; открывать закрывать; открыть закрыть;
начинать заканчивать; начать закончить; покупать продавать; купить продать; давать брать; дать взять;
помнить забывать; любить ненавидеть; смеяться плакать; спрашивать отвечать; спросить ответить;
включать выключать; включить выключить; поднимать опускать; поднять опустить; находить терять;
найти потерять; побеждать проигрывать; победить проиграть; увеличивать уменьшать; увеличить уменьшить;
соглашаться отказываться; согласиться отказаться; разрешать запрещать; разрешить запретить;
приближаться удаляться; принимать отклонять; принять отклонить; строить разрушать; рождаться умирать
"""


def clean(value: str) -> tuple[str | None, str | None]:
    """The word without markup, and the label it carried, or (None, label) to drop it."""
    text = value.replace("́", "").replace("̀", "").strip()
    label = None
    match = LABEL.match(text)
    if match:
        raw = (match.group(1) or match.group(2) or "").lower()
        parts = [part.strip(" .") for part in re.split(r"[\s.]+", raw) if part.strip(" .")]
        if parts:
            label = parts[0]
            if any(part not in REGISTER and part not in PARTIAL for part in parts):
                return None, label  # a language or a region, not a register
        text = text[match.end():]
    text = text.strip(" :;,.!?«»\"'()")
    if text.lower() in REGISTER or text.lower() in PARTIAL:
        return None, label  # a bare label left over from the markup: «разг»
    if not CYRILLIC_WORD.match(text) or len(text) < 2:
        return None, label
    return text, label


def refine(connection: sqlite3.Connection) -> dict[str, int]:
    rows = connection.execute(
        "SELECT s.link_id, s.entry_id, e.lemma, s.kind, s.value, s.source_id "
        "FROM sense_link s JOIN entry e ON e.entry_id = s.entry_id WHERE e.language = 'ru'").fetchall()

    synonyms: dict[str, set[str]] = defaultdict(set)
    antonyms: dict[str, set[str]] = defaultdict(set)
    cleaned: list[tuple[int, int, str, str, str | None, str | None, str | None]] = []
    dropped = 0
    for link_id, entry_id, lemma, kind, value, source in rows:
        word, label = clean(value)
        if word is None or word == lemma:
            dropped += 1
            cleaned.append((link_id, entry_id, lemma, kind, None, label, source))
            continue
        (synonyms if kind == "synonym" else antonyms)[lemma].add(word)
        cleaned.append((link_id, entry_id, lemma, kind, word, label, source))

    def confirmed_antonym(a: str, b: str) -> bool:
        if a in antonyms.get(b, ()):
            return True
        if any(b in antonyms.get(s, ()) for s in synonyms.get(a, ())):
            return True
        a_family = {a} | synonyms.get(a, set())
        return any(antonyms.get(s, set()) & a_family for s in synonyms.get(b, ()))

    def confirmed_synonym(a: str, b: str) -> bool:
        return a in synonyms.get(b, ()) or bool(synonyms.get(a, set()) & synonyms.get(b, set()))

    updates: list[tuple[str, float, int]] = []
    deletes: list[tuple[int]] = []
    seen: set[tuple[int, str, str]] = set()
    stats = {"links": len(rows), "markup_dropped": dropped, "antonyms_dropped": 0,
             "synonyms_confirmed": 0, "synonyms_unconfirmed": 0, "partial_dropped": 0, "duplicates": 0}

    for link_id, entry_id, lemma, kind, word, label, source in cleaned:
        if word is None:
            deletes.append((link_id,))
            continue
        key = (entry_id, kind, word)
        if key in seen:
            stats["duplicates"] += 1
            deletes.append((link_id,))
            continue
        seen.add(key)

        if source is None:  # the hand-written CC0 core: trusted as written
            updates.append((word, CURATED, link_id))
            continue

        if kind == "antonym":
            if confirmed_antonym(lemma, word):
                updates.append((word, ANTONYM, link_id))
            else:
                stats["antonyms_dropped"] += 1
                deletes.append((link_id,))
            continue

        if confirmed_synonym(lemma, word):
            stats["synonyms_confirmed"] += 1
            updates.append((word, CONFIRMED_SYNONYM, link_id))
        elif label in PARTIAL:
            stats["partial_dropped"] += 1
            deletes.append((link_id,))
        else:
            stats["synonyms_unconfirmed"] += 1
            updates.append((word, UNCONFIRMED_SYNONYM, link_id))

    connection.executemany("DELETE FROM sense_link WHERE link_id = ?", deletes)
    connection.executemany("UPDATE sense_link SET value = ?, relevance = ? WHERE link_id = ?", updates)

    # The curated pairs, both ways, for every Russian entry of either word.
    entries: dict[str, list[tuple[int, str]]] = defaultdict(list)
    for entry_id, lemma, pos in connection.execute("SELECT entry_id, lemma, pos FROM entry WHERE language = 'ru'"):
        entries[lemma.replace("ё", "е")].append((entry_id, pos))
    next_id = (connection.execute("SELECT MAX(link_id) FROM sense_link").fetchone()[0] or 0) + 1
    added = 0
    for pair in CURATED_ANTONYMS.replace("\n", " ").split(";"):
        words = pair.split()
        if len(words) != 2:
            continue
        for a, b in (words, words[::-1]):
            for entry_id, pos in entries.get(a.replace("ё", "е"), ()):
                exists = connection.execute(
                    "SELECT 1 FROM sense_link WHERE entry_id = ? AND kind = 'antonym' AND replace(value,'ё','е') = ?",
                    (entry_id, b.replace("ё", "е"))).fetchone()
                if exists:
                    connection.execute(
                        "UPDATE sense_link SET relevance = ? WHERE entry_id = ? AND kind = 'antonym' AND replace(value,'ё','е') = ?",
                        (CURATED, entry_id, b.replace("ё", "е")))
                    continue
                connection.execute(
                    "INSERT INTO sense_link VALUES (?,?,?,?,?,?,?)",
                    (next_id, entry_id, "antonym", b, pos, CURATED, "writelite-curated"))
                next_id += 1
                added += 1
    stats["curated_added"] = added
    connection.commit()
    return stats


if __name__ == "__main__":
    db = sqlite3.connect(sys.argv[1])
    print(refine(db))
    db.execute("VACUUM")
    db.close()
