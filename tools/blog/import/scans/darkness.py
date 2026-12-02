# Part of tools/blog/import/scans: how dark the top of each page is (a picture heads a carol in the illustrated reprint). Needs pillow.
import sys, os, json
from PIL import Image
P = sys.argv[1]; out = {}
for f in sorted(os.listdir(P)):
    if f.endswith(".png"):
        im = Image.open(os.path.join(P, f)).convert("L"); w, h = im.size
        top = im.crop((int(w*.1), int(h*.04), int(w*.9), int(h*.22))).resize((200, 60))
        px = list(top.getdata()); out[f[:-4]] = round(sum(p < 110 for p in px) / len(px), 3)
json.dump(out, open(sys.argv[2], "w"))
print(" ".join(f"{k[3:]}:{v}" for k, v in out.items()))
