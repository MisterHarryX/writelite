import sys, os, time, urllib.request
sys.path.insert(0, os.path.dirname(__file__))
from catalog import BOOKS
out = sys.argv[1]
total = 0
for bid, a, t, y, urls in BOOKS:
    for i, u in enumerate(urls):
        p = os.path.join(out, f'{bid}-{i}.html')
        if os.path.exists(p) and os.path.getsize(p) > 1000:
            total += os.path.getsize(p); continue
        for attempt in range(3):
            try:
                req = urllib.request.Request(u, headers={'User-Agent':'Mozilla/5.0'})
                data = urllib.request.urlopen(req, timeout=90).read()
                open(p,'wb').write(data); total += len(data)
                print('ok', bid, i, len(data), flush=True); break
            except Exception as e:
                print('retry', bid, i, e, flush=True); time.sleep(3)
        time.sleep(0.7)
print('TOTAL', total)
