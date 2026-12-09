"""Builds the paronym form table the in-app check reads.

    python ai/scripts/build_paronym_table.py

For every homophone set of resources/lexical/ru-confusion-sets.json (plus the
classic pairs below), every form of every member is mapped to the forms of the other members
in the same grammemes — «кампанию» → «компанию», «одень» → «надень», «надел» → «одел». The
forms come from pymorphy3/OpenCorpora, the same dictionary the form index is built from.

Writes models/writelite-paronym/forms.json.
"""
import json
from pathlib import Path

import pymorphy3

ROOT = Path(__file__).resolve().parents[2]
SETS = ROOT / "resources" / "lexical" / "ru-confusion-sets.json"
OUT = ROOT / "models" / "writelite-paronym" / "forms.json"

# The paronyms the check covers: the standard school list (the ЕГЭ paronym vocabulary) plus
# a few equally classic pairs. General knowledge, not taken from any benchmark. The paronym
# sets of ru-confusion-sets.json are NOT used wholesale: that file was written to generate
# training negatives and pairs loose meaning-neighbours («говорить / сказать», «главный /
# заглавный», «гордость / гордыня») that a reader does not confuse and the model flagged in
# correct text. Its homophone sets — same sound, different spelling — are all used.
CLASSIC = """
абонемент абонент; адресат адресант; артистический артистичный; бедный бедственный;
бережливый бережный; болотистый болотный; веский весомый; вдох вздох; восполнить дополнить;
гарантийный гарантированный; гуманистический гуманитарный гуманный; деловитый деловой;
демократический демократичный; длинный длительный; дипломант дипломат; добротный добрый;
доверительный доверчивый; дождевой дождливый; драматический драматичный; дружеский дружественный;
жестокий жёсткий; желанный желательный; жизненный житейский; жилищный жилой; зачинатель зачинщик;
злой злостный; искусный искусственный; исполнительный исполнительский; информативный информационный;
иронический ироничный; каменистый каменный; комфортабельный комфортный;
командированный командировочный; конный конский; ледяной ледовый; лесистый лесной;
личностный личный; мелкий мелочный; надеть одеть; наличие наличность; невежа невежда;
нестерпимый нетерпимый; обрывок отрывок; обхватить охватить; одинаковый одинокий;
отборный отборочный; поступок проступок; почтительный почтенный; практический практичный;
представительный представительский; признание признательность; продуктивный продуктовый;
производительный производственный; романтический романтичный; скрытый скрытный; сытый сытный;
тактический тактичный; удачливый удачный; хищнический хищный; царский царственный;
человеческий человечный; экономический экономичный экономный; эстетический эстетичный;
эффективный эффектный; этический этичный; представить предоставить; представление предоставление;
факт фактор; основать обосновать; остатки останки; здравица здравница; целый цельный;
водный водяной; песочный песчаный; глиняный глинистый; преемник приёмник; понятливый понятный;
роспись подпись; поделка подделка; привидение приведение; сторожил старожил
"""


CORE = {
    "nomn", "gent", "datv", "accs", "ablt", "loct", "voct", "gen2", "acc2", "loc2",
    "sing", "plur", "masc", "femn", "neut", "ms-f",
    "past", "pres", "futr", "1per", "2per", "3per", "indc", "impr", "incl", "excl", "actv", "pssv",
}


def main():
    morph = pymorphy3.MorphAnalyzer()

    groups = []
    skipped = []
    for s in json.loads(SETS.read_text(encoding="utf-8"))["sets"]:
        if s["kind"] != "homophone":
            continue
        members = [m for m in s["members"] if " " not in m]
        key = "|".join(s["members"])
        if len(members) < 2:
            continue
        groups.append(members)
    for line in CLASSIC.replace("\n", " ").split(";"):
        words = line.split()
        if len(words) >= 2 and not any(set(words) <= set(g) for g in groups):
            groups.append(words)

    def paradigm(lemma):
        """{frozenset(grammemes): form} for the lexeme of a lemma."""
        out = {}
        parses = morph.parse(lemma)[:2]
        # The lexeme whose dictionary form is the member; a plurale-tantum member such as
        # «остатки» is listed under «остаток», so failing that, the member's own parse.
        own = [p for p in parses if p.normal_form.replace("ё", "е") == lemma.replace("ё", "е")] or parses[:1]
        for parse in own:
            for form in parse.lexeme:
                # Only what makes two forms interchangeable in a sentence. Lexical marks
                # («Inmx», «Qual», «Sgtm», …) differ between partners and kept «привидение»
                # and «приведение» from ever matching.
                grams = set(form.tag.grammemes) & CORE
                if form.tag.POS == "NOUN":
                    grams -= {"masc", "femn", "neut", "ms-f"}
                pos = form.tag.POS
                out.setdefault((pos, frozenset(grams - {pos})), form.word)
        return out

    def own_lemma(member):
        return morph.parse(member)[0].normal_form.replace("ё", "е")

    table: dict[str, set[str]] = {}
    for members in groups:
        paradigms = {m: paradigm(m) for m in members}
        for m, own in paradigms.items():
            for (pos, grams), form in own.items():
                for other, theirs in paradigms.items():
                    if other == m:
                        continue
                    partner = theirs.get((pos, grams))
                    if partner is None and pos == "INFN":
                        partner = theirs.get(("INFN", grams))
                    if not partner or partner == form:
                        continue
                    # Only a form that is first of all this member: «есть» is in the paradigm of
                    # «быть» (via «будет»), but a reader means «быть» or «есть» (to eat), never
                    # «будить» — mapping it made «что есть мочи» a «будит».
                    if morph.parse(form)[0].normal_form.replace("ё", "е") not in {m.replace("ё", "е"), own_lemma(m)}:
                        continue
                    table.setdefault(form.replace("ё", "е"), set()).add(partner)

    OUT.parent.mkdir(parents=True, exist_ok=True)
    OUT.write_text(json.dumps({
        "version": 1,
        "source": "ru-confusion-sets.json (homophone, paronym) + classic pairs; forms from pymorphy3/OpenCorpora",
        "sets": len(groups),
        "skipped": skipped,
        "forms": {k: sorted(v) for k, v in sorted(table.items())},
    }, ensure_ascii=False, indent=0), encoding="utf-8")
    print(f"sets {len(groups)}  skipped {len(skipped)}  forms {len(table)}  -> {OUT} ({OUT.stat().st_size} bytes)")


if __name__ == "__main__":
    main()
