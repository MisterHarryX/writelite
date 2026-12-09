"""Converts az.lib.ru HTML pages into WriteLite .wlbook files (gzip JSON, see BookContent.cs)."""
import gzip, html, json, os, re, sys
from html.parser import HTMLParser

sys.path.insert(0, os.path.dirname(__file__))
from catalog import BOOKS

SUP = str.maketrans('0123456789*', '⁰¹²³⁴⁵⁶⁷⁸⁹*')
BOLD, ITALIC = 1, 2


def dashes(text):
    text = re.sub(r'(^|\s)--(?=\s|$)', r'\1—', text)
    text = re.sub(r'(^|\s)--(?=\S)', r'\1— ', text)
    text = re.sub(r'(?<=\S)--(?=\s|$)', ' —', text)
    text = text.replace('--', '—')
    # Some editions set the dash as a lone hyphen: "- Мы с вами попутчики".
    text = re.sub(r'(^|\s)-(?=\s)', r'\1—', text)
    return text


KEY2 = re.compile(r'^(ЧАСТЬ|Часть|КНИГА|Книга|ТОМ|Том|ДЕЙСТВИЕ|Действие|ЭПИЛОГ|Эпилог|ПРОЛОГ|Пролог)\b')
KEY3 = re.compile(r'^(ГЛАВА|Глава|ЯВЛЕНИЕ|Явление|[IVXLC]+\.?(\s|$)|\d{1,3}\.?$)')


def heading_level(text, emphatic):
    """Level for a short line that reads as a heading, or 0."""
    if not text or len(text) > 90:
        return 0
    first = text.split('\n')[0].strip(' .*')
    if KEY2.match(first):
        return 2
    if KEY3.match(first):
        return 3
    letters = [ch for ch in first if ch.isalpha()]
    if emphatic and letters and all(ch.isupper() for ch in letters) and len(first) < 70:
        return 3
    return 0


class Unit:
    def __init__(self, kind='p', align=None):
        self.kind = kind        # p, h, q (epigraph), c (centred), pre
        self.level = 0
        self.align = align
        self.parts = []         # (text, style)
        self.indented = False   # starts with a run of spaces (verse in <dd>)

    def add(self, text, style):
        if text:
            self.parts.append((text, style))

    def plain(self):
        return ''.join(t for t, _ in self.parts)


class Parser(HTMLParser):
    """Linearises the page body into units: one per <dd>, <p>, heading or <pre> block."""

    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.units = []
        self.cur = None
        self.style = 0
        self.stack_b = 0
        self.stack_i = 0
        self.heading = 0
        self.align = []
        self.in_pre = False
        self.in_sup = 0
        self.skip = 0

    def flush(self):
        if self.cur is not None and (self.cur.plain().strip() or self.cur.kind == 'blank'):
            self.units.append(self.cur)
        self.cur = None

    def start_unit(self):
        self.flush()
        align = self.align[-1] if self.align else None
        if self.in_pre and not self.heading:
            self.cur = Unit('pre')
            return
        if self.heading:
            unit = Unit('h', align)
            unit.level = self.heading
        elif align == 'right':
            unit = Unit('q', 'r')
        elif align == 'center':
            unit = Unit('c', 'c')
        else:
            unit = Unit('p')
        self.cur = unit

    def handle_starttag(self, tag, attrs):
        tag = tag.lower()
        attrs = dict((k.lower(), (v or '').lower()) for k, v in attrs)
        if tag in ('script', 'style', 'form', 'select'):
            self.skip += 1
            return
        if tag == 'pre':
            self.flush()
            self.in_pre = True
            self.cur = Unit('pre')
            return
        if tag in ('h1', 'h2', 'h3', 'h4', 'h5', 'h6'):
            self.flush()
            self.heading = {'h1': 2, 'h2': 2, 'h3': 2, 'h4': 3, 'h5': 3, 'h6': 3}[tag]
            self.start_unit()
            return
        if tag == 'div':
            self.align.append(attrs.get('align'))
            if not self.in_pre:
                self.start_unit()
            return
        if tag in ('center',):
            self.align.append('center')
            return
        if tag in ('dd', 'p', 'li') and not self.in_pre:
            if tag == 'p' and self.cur is not None and not self.cur.plain().strip():
                return
            self.start_unit()
            return
        if tag == 'br':
            if self.in_pre:
                self.handle_data('\n')
            elif self.cur is not None and self.cur.kind in ('h', 'q', 'c'):
                self.cur.add('\n', 0)
            else:
                self.start_unit()
            return
        if tag in ('b', 'strong'):
            self.stack_b += 1
        elif tag in ('i', 'em'):
            self.stack_i += 1
        elif tag == 'sup':
            self.in_sup += 1

    def handle_endtag(self, tag):
        tag = tag.lower()
        if tag in ('script', 'style', 'form', 'select'):
            self.skip = max(0, self.skip - 1)
            return
        if tag == 'pre':
            self.flush()
            self.in_pre = False
            return
        if tag in ('h1', 'h2', 'h3', 'h4', 'h5', 'h6'):
            self.flush()
            self.heading = 0
            return
        if tag == 'div':
            if self.align:
                self.align.pop()
            if not self.in_pre and self.cur is not None and self.cur.kind in ('q', 'c'):
                self.flush()
            return
        if tag == 'center':
            if self.align:
                self.align.pop()
            return
        if tag in ('b', 'strong'):
            self.stack_b = max(0, self.stack_b - 1)
        elif tag in ('i', 'em'):
            self.stack_i = max(0, self.stack_i - 1)
        elif tag == 'sup':
            self.in_sup = max(0, self.in_sup - 1)

    def handle_data(self, data):
        if self.skip:
            return
        data = dashes(data)
        if self.cur is None:
            if not data.strip():
                return
            if self.in_pre:
                self.cur = Unit('pre')
            else:
                self.start_unit()
        if self.in_sup:
            data = data.strip().translate(SUP)
        style = (BOLD if self.stack_b else 0) | (ITALIC if self.stack_i else 0)
        if not self.in_pre:
            if not self.cur.parts:
                stripped = data.replace(' ', ' ')
                lead = len(stripped) - len(stripped.lstrip(' '))
                # az.lib.ru sets verse in <dd> with a run of spaces after the &nbsp; indent.
                self.cur.indented = self.cur.indented or lead >= 4
                data = stripped.lstrip()
            data = re.sub(r'[ \t\r\n]+', ' ', data)
        self.cur.add(data, style)


def body_of(page):
    start = page.find('Собственно произведение')
    if start < 0:
        start = page.find('<noindex>')
    else:
        start = page.find('>', start) + 1
    end = page.find('</noindex>', start)
    if end < 0:
        end = len(page)
    return page[start:end]


BIBLIO = re.compile(r'(//|https?:|собрание\s+сочинений|издательств|Изд\.|Гослитиздат|OCR|Оригинал здесь|Источник|Т\. \d|С\. \d|Электронн|Подготовк|Примечания:|ABBYY|редакц|редактор|Организатор|@|\bМ\.:|\bЛ\.:|Наука, \d|\d{4}\.?$)', re.I)
NOTES_HEAD = re.compile(r'^\s*(ПРИМЕЧАНИЯ|Примечания|КОММЕНТАРИИ|Комментарии|ПРИМЕЧАНИЯ И КОММЕНТАРИИ)\s*\.?\s*$')
EDITORIAL = re.compile(r'^\s*(Стр\.|С\.)\s*\d+', re.M)


def make_block(kind, text, spans=None, level=0, align=None):
    block = {'k': kind, 't': text}
    if spans:
        block['s'] = spans
    if level:
        block['l'] = level
    if align:
        block['a'] = align
    return block


def unit_text(unit, strip_lines=False):
    text, spans = '', []
    for part, style in unit.parts:
        part = part.replace(' ', ' ')
        if style and part.strip():
            spans.append([len(text), len(part), style])
        text += part
    lead = len(text) - len(text.lstrip())
    text = text.strip()
    spans = [[max(0, s - lead), l, st] for s, l, st in spans if s - lead < len(text)]
    spans = [[s, min(l, len(text) - s), st] for s, l, st in spans if min(l, len(text) - s) > 0]
    return text, spans


def styled_chars(unit):
    text, styles = [], []
    for part, style in unit.parts:
        text.append(part)
        styles.extend([style] * len(part))
    return ''.join(text), styles


def spans_of(styles):
    spans, start = [], None
    for index, style in enumerate(styles + [0]):
        if start is not None and (index == len(styles) or style != styles[start]):
            if styles[start]:
                spans.append([start, index - start, styles[start]])
            start = None
        if start is None and index < len(styles) and style:
            start = index
    return spans


def pre_blocks(unit):
    """
    Text set in <pre>, one source line per line (often one <dd> per line). A line indented by
    spaces starts a paragraph; an unindented line continues the one before; a blank line ends
    a group. A group of short one-line paragraphs is verse; a lone capitals line is a heading.
    """
    raw, styles = styled_chars(unit)
    lines = []
    position = 0
    for line in raw.split('\n'):
        line_styles = styles[position:position + len(line)]
        position += len(line) + 1
        lead_nbsp = len(line) - len(line.lstrip(' '))
        lead_nbsp = min(lead_nbsp, 3)
        line, line_styles = line[lead_nbsp:], line_styles[lead_nbsp:]
        line = line.replace(' ', ' ').replace('\r', ' ').replace('\t', '    ')
        lines.append((line, line_styles))

    groups, group, paragraph = [], [], None
    for line, line_styles in lines:
        if not line.strip():
            if group:
                groups.append(group)
            group, paragraph = [], None
            continue
        lead = len(line) - len(line.lstrip(' '))
        stripped = line.strip(' ')
        st = line_styles[lead:lead + len(stripped)]
        if paragraph is None or lead >= 2:
            paragraph = [(stripped, st)]
            group.append(paragraph)
        else:
            paragraph.append((stripped, st))
    if group:
        groups.append(group)

    def join(parts, glue):
        text, st = '', []
        for index, (piece, piece_styles) in enumerate(parts):
            if index:
                text += glue
                st += [0] * len(glue)
            text += piece
            st += list(piece_styles) + [0] * (len(piece) - len(piece_styles))
        if glue == ' ':
            # Justified source text pads words with double spaces.
            out, out_st = [], []
            for ch, sty in zip(text, st):
                if ch == ' ' and out and out[-1] == ' ':
                    continue
                out.append(ch)
                out_st.append(sty)
            text, st = ''.join(out), out_st
        return text, st

    out = []
    for group in groups:
        single = all(len(p) == 1 for p in group)
        short = all(len(p[0][0]) < 78 for p in group)
        if len(group) == 1 and len(group[0]) == 1:
            text, st = group[0][0]
            level = heading_level(text, emphatic=True)
            if level:
                out.append(make_block('h', text.strip(' *'), level=level, align='c'))
            else:
                out.append(make_block('p', text, spans_of(list(st)), align='j'))
            continue
        if single and short and len(group) >= 2:
            text, st = join([p[0] for p in group], '\n')
            out.append(make_block('v', text, spans_of(st)))
            continue
        for p in group:
            text, st = join(p, ' ')
            out.append(make_block('p', text, spans_of(st), align='j'))
    return out


def convert_page(page):
    parser = Parser()
    parser.feed(body_of(page))
    parser.flush()
    units = parser.units

    blocks = []
    verse = []          # pending verse lines (from indented <dd>)

    def flush_verse():
        if verse:
            lines = [l for l in verse]
            while lines and not lines[-1][0].strip():
                lines.pop()
            if lines:
                text = '\n'.join(l[0] for l in lines)
                spans, offset = [], 0
                for line, line_spans in lines:
                    spans += [[offset + s, l, st] for s, l, st in line_spans]
                    offset += len(line) + 1
                blocks.append(make_block('v', text, spans))
            verse.clear()

    for unit in units:
        if unit.kind == 'pre':
            flush_verse()
            blocks += pre_blocks(unit)
            continue

        text, spans = unit_text(unit)
        if unit.kind == 'h':
            flush_verse()
            lines = [l.strip() for l in text.split('\n') if l.strip()]
            if lines:
                blocks.append(make_block('h', '\n'.join(lines), level=unit.level, align='c'))
            continue
        if unit.kind == 'q':
            flush_verse()
            blocks.append(make_block('q', text, spans, align='r'))
            continue
        if unit.kind == 'c':
            flush_verse()
            level = heading_level(text, emphatic=True)
            if level:
                lines = [l.strip() for l in text.split('\n') if l.strip()]
                blocks.append(make_block('h', '\n'.join(lines), level=level, align='c'))
            elif text:
                blocks.append(make_block('p', text, spans, align='c'))
            continue

        all_bold = bool(text) and bool(spans) and sum(l for _, l, st in spans if st & BOLD) >= len(text.strip()) - 1
        level = heading_level(text, emphatic=all_bold) if (all_bold or len(text) < 40) else 0
        if level and (all_bold or KEY2.match(text) or KEY3.match(text)) and not text.startswith('—'):
            if all_bold or len(text) < 30:
                flush_verse()
                blocks.append(make_block('h', text, level=level, align='c'))
                continue

        if unit.indented and len(text) < 110:
            verse.append((text, spans))
            continue
        if not text:
            if verse:
                flush_verse()
            continue
        flush_verse()
        blocks.append(make_block('p', text, spans, align='j'))
    flush_verse()

    # Merge runs of headings ("ГЛАВА I" + "СЕРЖАНТ ГВАРДИИ") into one two-line heading.
    merged = []
    for block in blocks:
        if merged and block['k'] == 'h' and merged[-1]['k'] == 'h' and merged[-1].get('l') == block.get('l') \
                and len(merged[-1]['t']) < 60 and len(block['t']) < 80:
            merged[-1]['t'] += '\n' + block['t']
            continue
        merged.append(block)
    return merged


JUNK = re.compile(r'(Версия \d|Оригинал|^[\W_—]+$|OCR|Вычитка|Spellcheck|Происхождение|Изд\.|издание)')


def strip_front_matter(blocks, author=None, title=None):
    """Drops the bibliographic lines az.lib.ru (and the scans it took from) put before the text."""
    out = list(blocks)
    names = set()
    if author:
        surname = author.split()[-1]
        names = {norm(surname)}
    window = 0
    index = 0
    while index < len(out) and window < 16:
        block = out[index]
        window += 1
        text = block['t']
        key = norm(text)
        junk = (
            BIBLIO.search(text) or JUNK.search(text) or len(text.strip()) < 3
            or (names and len(text) < 60 and any(n and n in key for n in names))
            or (title and key.startswith(norm(title)[:10]) and len(text) < 80 and block['k'] != 'h')
        )
        if junk and block['k'] != 'sep':
            out.pop(index)
            continue
        if block['k'] == 'p' and len(text) > 200:
            break
        index += 1
    return out


def strip_edition_notes(blocks):
    out, skipping = [], False
    for block in blocks:
        if block['k'] == 'h':
            skipping = bool(re.search(r'электронн|от редакции|от издател', block['t'], re.I))
            if skipping:
                continue
        if not skipping:
            out.append(block)
    return out


def strip_back_matter(blocks):
    """Cuts an editorial commentary section ("Стр. 332. ...") at the end of the book."""
    total = sum(len(b['t']) for b in blocks) or 1
    seen = 0
    for index, block in enumerate(blocks):
        seen += len(block['t'])
        if block['k'] in ('h', 'p') and NOTES_HEAD.match(block['t']) and seen / total > 0.55:
            tail = '\n'.join(b['t'] for b in blocks[index:])
            if len(EDITORIAL.findall(tail)) >= 3 or 'комментар' in block['t'].lower():
                return blocks[:index]
    # Commentary without a heading: a run of "Стр. N." paragraphs at the very end.
    end = len(blocks)
    while end > 0 and EDITORIAL.match(blocks[end - 1]['t']):
        end -= 1
    if len(blocks) - end >= 3:
        return blocks[:end]
    return blocks


def norm(text):
    return re.sub(r'[^а-яa-z0-9]', '', text.lower().replace('ё', 'е'))


def build(book_id, author, title, year, pages):
    body = []
    for page in pages:
        blocks = strip_back_matter(strip_front_matter(strip_edition_notes(convert_page(page)), author, title))
        body += blocks

    # Our own title page replaces a duplicate title heading at the very start.
    while body and body[0]['k'] == 'h' and norm(body[0]['t']).startswith(norm(title)[:12]) and len(body[0]['t']) < 80:
        body.pop(0)

    blocks = [
        make_block('h', title, level=1, align='c'),
        make_block('p', f'{author} · {year}', [[0, len(author) + 3 + len(year), 16]], align='c'),
        {'k': 'sep'},
    ] + body
    return {'v': 2, 'title': title, 'author': author, 'year': year, 'blocks': blocks}


def main(raw_dir, out_dir):
    os.makedirs(out_dir, exist_ok=True)
    catalog = []
    for book_id, author, title, year, urls in BOOKS:
        pages = []
        for index in range(len(urls)):
            with open(os.path.join(raw_dir, f'{book_id}-{index}.html'), 'rb') as handle:
                pages.append(handle.read().decode('cp1251', 'replace'))
        book = build(book_id, author, title, year, pages)
        data = json.dumps(book, ensure_ascii=False, separators=(',', ':')).encode('utf-8')
        path = os.path.join(out_dir, book_id + '.wlbook')
        with gzip.open(path, 'wb', compresslevel=9) as handle:
            handle.write(data)
        chars = sum(len(b.get('t') or '') for b in book['blocks'])
        heads = sum(1 for b in book['blocks'] if b['k'] == 'h')
        verses = sum(1 for b in book['blocks'] if b['k'] == 'v')
        catalog.append({'id': book_id, 'author': author, 'title': title, 'year': year, 'file': book_id + '.wlbook'})
        print(f'{book_id:34} chars={chars:8} blocks={len(book["blocks"]):6} heads={heads:4} verse={verses:5} gz={os.path.getsize(path)//1024}k')
    with open(os.path.join(out_dir, 'catalog.json'), 'w', encoding='utf-8') as handle:
        json.dump({'folder': 'Рекомендации', 'source': 'az.lib.ru (Библиотека Мошкова, раздел «Классика»)', 'books': catalog},
                  handle, ensure_ascii=False, indent=1)


if __name__ == '__main__':
    main(sys.argv[1], sys.argv[2])
