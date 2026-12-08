"""Turn the generated sprites (fall/bump poses, and the standing poses redrawn in the animation proportions) into game-ready WebP files.

Usage (Python 3 with Pillow, numpy and scipy):
    py -I scripts/prepare-sprites.py <folder with the original PNGs> [--out characters/claude] [--sheet compare.png] [--only name,name]

What it does for each sprite:
  1. Reads the transparent PNG and snaps nearly opaque pixels (alpha >= 250) to fully opaque.
  2. Optionally removes small detached pieces (the grey sway arcs on the stagger images).
  3. Scales it so the character matches the standing sprites (see SCALE below), crops the empty space,
     and puts it on a transparent canvas 640 px high, standing on the bottom edge, centred horizontally.
     Unlike CrossPet's prepare.py it never scales a sprite up to 640 px high, so sitting and lying poses
     stay their real size.
  4. Saves WebP (quality 92).
"""
import argparse
import os
import sys

import numpy as np
from PIL import Image, ImageDraw
from scipy import ndimage

HEIGHT = 640
WIDTH = 640  # wider sprites get clipped in the pet window
# The bump sprite (character 1174 px high in the 1254 px original) maps to the full 640 px, like the
# standing sprites. The other factors were tuned by eye in the pet window next to idle.webp, so the
# character reads about as big as she usually does (sitting and lying poses stay a little lower).
BASE = HEIGHT / 1174

# original file name -> (output name, size factor, remove detached sway arcs)
SPRITES = {
    "橙發花飾少女的受擊姿態.png": ("bonk", 1.0, False),
    "眩暈搖擺的花飾少女.png": ("stagger", F_STAND := 0.95, True),
    "暈乎乎的橙發花飾少女.png": ("stagger-2", F_STAND, True),
    "橙發少女跌倒抱書萌態插畫.png": ("fallen", 0.92, False),
    "克勞德趴地臉朝下的可愛場景.png": ("faceplant", 0.95, False),
    # getup（爬起）2026-11-06 起不用了：原圖 01e1ee1d…_720.png（第三版）、橙發少女努力起身.png（第一版）
}

# 2026-11-05 按動畫比例重畫的 20 張站立立繪（提示詞見 docs/prompts/立绘重画-统一比例/）。
# 生圖時人物大小不固定（同一套提示詞，人物高 1114–1242 px 不等），所以不用固定係數，而是每張單獨縮放：
# 人物從腳底到頭頂縮到 PERSON 高（和待機圖 idle.webp 一樣）。帽子不算人物：第三個數是帽子高出頭頂多少畫素（原圖裡量的），
# 帽子也要裝進 640 高的畫布，裝不下時整張縮小（戴派對帽的元旦會比別的小一點）。
# original file name -> (output name, hat px above the head, remove detached pieces)
PERSON = 638
STANDING = {
    # 第二輪（21:25 放進來的這一批）。第一輪（20:25）按舊提示詞畫，腿露太多、人偏瘦高，沒用
    "f290517545a8fbc18e5cae6f4b36edae_720.png": ("listening", 0, False),
    "fdca2cd3f5645517d1356d76f333faaa_720.png": ("reading", 0, False),
    "502c419be016cf212c25f9673c50521b_720.png": ("busy_left", 0, False),
    "be3f062a7950f18cf7eff77d83672445_720.png": ("busy_right", 0, False),
    "28ef8401960f0826115cd4d6a494bbfd_720.png": ("searching", 0, False),
    "923f6301baf6769ecfee7c471fdfba0e_720.png": ("oops", 0, False),
    "c38cbab2c033c78b9e2362b99132a80b_720.png": ("tired", 0, False),
    "652d9dbc99c5b4fd4e57c104fe83c0f1_720.png": ("puffed", 0, False),
    "6a54bf089f8413ef42b9af0933ffdaeb_720.png": ("sulk", 0, False),
    "4f15013daf5fd80e0d08c7e7fd6c69ad_720.png": ("dizzy", 0, False),
    "4f44f9804ae59e69d9ea8a77a9629187_720.png": ("coaxed", 0, False),
    "aefe895d0a39b69bcbdbdc75261e04d9_720.png": ("forgiven", 0, False),
    "96a5a8f850cae2a6b6c056ef63b9af51_720.png": ("greet_dawn", 75, False),
    "cf7a0e5de88ff904afbbcb144d32332f_720.png": ("greet_morning", 0, False),
    "b84ffd377046421c9908894ef4cf05ac_720.png": ("greet_noon", 0, False),
    "761b2dca91f1a8f1ab55b3555160b3d1_720.png": ("greet_afternoon", 0, False),
    "a55e95904b1b2265dca781e5c81e4f81_720.png": ("greet_evening", 0, False),
    "48596cda49720f7cf208f4e49d1ccf39_720.png": ("greet_night", 0, False),
    "66ecac6aa29a22e4a97e887e41137342_720.png": ("fest_newyear", 140, False),
    # fest_national（國慶）2026-11-05 使用者決定不要了，原圖 f7ce2230…_720.png 沒用
    # 2026-11-06 得意按新比例重畫（Codex 指令列，提示詞 docs/prompts/立绘重画-统一比例/得意-2026-11-06-提示词.md）；花冠高出頭頂約 125 px
    "proud_codex_8c33ee85.png": ("proud", 125, False),
    # 2026-11-06 不耐煩換回靜態圖（傲嬌生氣動畫改成點選反應），按新比例重畫：第一版腿太長，第二版照鼓臉的身材畫
    "annoyed_codex_efd020f2.png": ("annoyed", 0, False),
}


# 2026-11-06 碰邊一套按新比例重畫 + 補幀（Codex 指令列生成，原圖在 D:\claudia圖codex生成，提示詞見
# docs/prompts/碰边补帧/）。連著翻頁播放，所以同一套裡人物大小和位置要接得上：
#   - 縮放是原影像素的固定倍數（憑眼按頭的大小和待機圖對齊；生圖時坐著、跪著的頭會畫得偏大）
#   - 水平按頭的中線對齊（畫面上 30% 裡不透明畫素的平均 x），書掉在哪邊人都不跳；趴地兩張身體橫著，按整體中心
#   - 畫布左右對稱地包住對齊線，網頁按畫布中心擺放，對齊線就落在中間
# original file name -> (output name, scale, anchor: 'head' / 'box')
SEQUENCE = {
    "bonk_codex_b4a59525.png": ("bonk", 0.523, "head"),
    "bonk-2_codex_edb0559f.png": ("bonk-2", 0.520, "head"),
    "bonk-3_codex_4fb85672.png": ("bonk-3", 0.510, "head"),
    "stagger_codex_5c0b840e.png": ("stagger", 0.51, "head"),
    "stagger-2_codex_7bead917.png": ("stagger-2", 0.50, "head"),
    "stagger-3_codex_e91054b2.png": ("stagger-3", 0.51, "head"),
    "faceplant_codex_8505d95c.png": ("faceplant", 0.52, "box"),
    "faceplant-2_codex_fe7688c3.png": ("faceplant-2", 0.60, "box"),
    "fallen-1_codex_886961a1.png": ("fallen-1", 0.50, "head"),
    "fallen_codex_c400066f.png": ("fallen", 0.49, "head"),
    # fallen-2 第二版 864e3e50 頭頂頭髮堆太高、像在生氣（使用者 2026-11-06 說頭奇怪、糊），換第三版
    "fallen-2_codex_105ef5c9.png": ("fallen-2", 0.48, "head"),
    # 爬起三張（getup_codex_e8aded8d / getup-2_codex_d327e671 / getup-3_codex_06631ed6，縮放 0.50 / 0.49 / 0.528）
    # 2026-11-06 使用者決定不要爬起：坐著、趴著兩種倒法接不上同一套爬起，倒地後直接站回去接情緒
}
# 2026-11-06 工作狀態補幀（迴圈翻頁）：有事問你、派任務按新比例重畫了底圖；查資料、看書的底圖沿用第二輪原圖，
# 改成和第二幀一樣按頭的中線對齊。同一套用同一個縮放（按頭寬對齊；Codex 畫的第二幀普遍大一成，只能縮到放得下）
SEQUENCE.update({
    "asking_codex_6230b903.png": ("asking", 0.518, "head"),
    # asking-2 2026-11-07 使用者：有事問你不要翻頁了，只留一張靜態圖（原圖 asking-2_codex_5dcde9b2.png）
    # asking-3 2026-11-07 使用者：有事問你不要翻頁了，只留一張靜態圖（原圖 asking-3_codex_b6f45a25.png）
    # asking-4（揮手）2026-11-07 第四版起不用了：書換成了合上的另一本，和底圖對不上（原圖 asking-4_codex_d1e3c4a3.png）
    "delegating_codex_82a64aac.png": ("delegating", 0.512, "head"),
    "delegating-2_codex_02ee3446.png": ("delegating-2", 0.512, "head"),
    "delegating-3_codex_3ed994ae.png": ("delegating-3", 0.566, "head"),   # 這張人畫小了一成
    "28ef8401960f0826115cd4d6a494bbfd_720.png": ("searching", 0.567, "head"),
    "searching-2_codex_c2d0ece3.png": ("searching-2", 0.506, "head"),
    "reading-m1_codex_e5104678.png": ("reading", 0.505, "head"),   # 2026-11-07 第五輪：原底圖 fdca2cd3…_720 是早一輪畫的，頭大一圈、書大、臉偏低，翻頁時人像在縮放；改用和翻頁那張同一批的 reading-m1
    "reading-2_codex_2b7ebcd6.png": ("reading-2", 0.508, "head"),
})
# 2026-11-07 中間幀（銜接圖）：上面八套相鄰兩幀之間各加一張，翻頁更順（提示詞見 docs/prompts/中间帧/）。
# 縮放按前後兩幀折算：站著的按人物高、坐著和傾倒的按頭寬、趴地的按整體寬（build/codex-imagegen/fit_mid.py）
SEQUENCE.update({
    "bonk-m0_codex_e4c094fa.png": ("bonk-m0", 0.515, "head"),   # 2026-11-07 使用者說撞頭不順：bonk 縮著脖子、bonk-m1 頭已經抬起來了，中間補一張
    "bonk-m1_codex_1878d075.png": ("bonk-m1", 0.514, "head"),
    # bonk-m2 第一版 59688d70 按頭的手換到了另一邊，重畫為這版
    "bonk-m2_codex_53d07d75.png": ("bonk-m2", 0.509, "head"),
    "stagger-m1_codex_63b6ffeb.png": ("stagger-m1", 0.499, "head"),
    "stagger-m2_codex_077b5ded.png": ("stagger-m2", 0.517, "head"),
    "faceplant-m1_codex_52039c7e.png": ("faceplant-m1", 0.562, "box"),
    # asking-m2/m3/m4 第一版的頭和底圖不是同一個頭（像在扭頭），delegating-m2/m3 第一版沒畫在半路上，都重畫了（2026-11-07）
    # fallen-m1 第一版 e347f0ee 眉頭壓著像在瞪人，重畫為這版
    "fallen-m1_codex_37e10e2e.png": ("fallen-m1", 0.476, "head"),
    # asking-m2 2026-11-07 使用者：有事問你不要翻頁了，只留一張靜態圖（原圖 asking-m2_codex_83bfbf18.png）
    # asking-m3 2026-11-07 使用者：有事問你不要翻頁了，只留一張靜態圖（原圖 asking-m3_codex_7181c550.png）
    # asking-m4（揮手）2026-11-07 第四版起不用了：書換成了合上的另一本，和底圖對不上（原圖 asking-m4_codex_35073c28.png）
    "delegating-m1_codex_20ef46ae.png": ("delegating-m1", 0.511, "head"),
    "delegating-m2_codex_96e50bea.png": ("delegating-m2", 0.513, "head"),
    "delegating-m2b_codex_96db1864.png": ("delegating-m2b", 0.513, "head"),
    "delegating-m3_codex_138d19e9.png": ("delegating-m3", 0.512, "head"),
    "delegating-m3b_codex_b7345921.png": ("delegating-m3b", 0.510, "head"),
    "searching-m1_codex_4b01a52e.png": ("searching-m1", 0.505, "head"),
    # reading-m1 2026-11-07 第五輪起改作看書的底圖（見上面 reading 那行）
})
# 2026-11-07 站著的五套（撞頭、有事問你、派任務、查資料、看書）改成按頭頂對齊重算縮放（build/codex-imagegen/crown.py）：
# 原來按腳貼地、各自縮放，Codex 每張畫的身長不一樣，翻頁時頭頂上下跳十幾到二十畫素，看著像在縮放
MAX_WIDTH = 880  # 畫布再寬，網頁裡 object-fit: contain 會把整張縮小，和別的幀不一樣大


def prepare_anchored(path, scale, anchor):
    im = Image.open(path).convert("RGBA")
    a = np.array(im)
    a[:, :, 3][a[:, :, 3] >= 250] = 255
    a, removed = clean(a, False)
    solid = a[:, :, 3] >= 64
    ys, xs = np.nonzero(solid)
    top, bottom, left, right = ys.min(), ys.max(), xs.min(), xs.max()
    if anchor == "head":
        band = solid[top:top + int((bottom - top) * 0.3)]
        cx = np.nonzero(band)[1].mean()
    else:
        cx = (left + right) / 2
    im = Image.fromarray(a).crop((0, top, a.shape[1], bottom + 1))
    w, h = round(im.width * scale), round(im.height * scale)
    im = im.resize((w, h), Image.LANCZOS)
    cx *= scale
    l, r = left * scale, (right + 1) * scale
    half = int(np.ceil(max(cx - l, r - cx))) + 2
    if h > HEIGHT or 2 * half > MAX_WIDTH:
        sys.exit(f"{path}: too big after scaling ({2 * half}x{h})")
    canvas = Image.new("RGBA", (2 * half, HEIGHT), (0, 0, 0, 0))
    canvas.paste(im, (round(half - cx), HEIGHT - h - 1), im)
    return canvas, removed


def clean(a, specks, keep_ratio=0.01, solid=64, edge=3):
    """Keep only the clearly visible pieces plus a few pixels of their soft edge.

    Pieces are found on clearly opaque pixels (alpha >= solid), because faint noise can bridge a sway arc
    to the hair. With specks=True every piece smaller than keep_ratio of the largest is dropped too (the
    sway arcs), which still keeps a dropped book. Everything else, including stray faint noise, is cleared.
    """
    strong = a[:, :, 3] >= solid
    labels, n = ndimage.label(strong, structure=np.ones((3, 3)))
    sizes = ndimage.sum(strong, labels, range(1, n + 1))
    removed = []
    keep = np.zeros_like(strong)
    for i, size in enumerate(sizes, start=1):
        if specks and size < sizes.max() * keep_ratio:
            if size >= 50:
                ys, xs = np.nonzero(labels == i)
                removed.append((int(size), (int(xs.min()), int(ys.min()), int(xs.max()), int(ys.max()))))
        else:
            keep |= labels == i
    keep = ndimage.binary_dilation(keep, iterations=edge)
    a[~keep] = 0
    return a, removed


def prepare(path, factor, specks, hat=None):
    """factor：按原影像素乘 BASE * factor；hat 不為 None 時改成按人物身高縮放（扣掉 hat 畫素的帽子），見 STANDING"""
    im = Image.open(path).convert("RGBA")
    a = np.array(im)
    alpha = a[:, :, 3]
    alpha[alpha >= 250] = 255
    a, removed = clean(a, specks)
    im = Image.fromarray(a)
    im = im.crop(im.getchannel("A").getbbox())
    scale = BASE * factor if hat is None else PERSON / (im.height - hat)
    w, h = round(im.width * scale), round(im.height * scale)
    if h > HEIGHT:  # never taller than the canvas
        w, h = round(w * HEIGHT / h), HEIGHT
    if w > WIDTH:
        w, h = WIDTH, round(h * WIDTH / w)
    im = im.resize((w, h), Image.LANCZOS)
    canvas = Image.new("RGBA", (w + 2, HEIGHT), (0, 0, 0, 0))
    canvas.paste(im, (1, HEIGHT - h - 1), im)
    return canvas, removed


# 頭用底圖的畫素（2026-11-07）：有事問你的幾張變化幀，Codex 每張畫的眼睛都不一樣，翻頁時眼睛一直在變（使用者說怪）。
# 處理完以後把底圖領口以上原樣貼上去，只留變化幀領口以下的身子、手和書。按眼睛那一塊對齊（小範圍模板匹配），
# 領口處 FEATHER 畫素漸變過渡。表：變化幀 -> (底圖, 領口在畫布上的高度)
HEAD_FROM = {}   # 有事問你用過（第四輪），翻頁去掉後空著
FEATHER = 10


def _on_white(im):
    bg = Image.new("RGBA", im.size, "white")
    bg.alpha_composite(im)
    return np.array(bg.convert("L")).astype(float)


def head_offset(base, var, cut):
    """var 相對 base 要挪多少（dx, dy）才讓眼睛那一塊重合；兩張都按畫布中心比"""
    gb, gv = _on_white(base), _on_white(var)
    cb, cv = base.width // 2, var.width // 2
    y0, y1 = int(cut * 0.52), int(cut * 0.88)          # 眼睛那一帶
    t = gb[y0:y1, cb - 110: cb + 110]; t = t - t.mean(); tn = np.sqrt((t * t).sum())
    best = (-2, 0, 0)
    for dy in range(-16, 17):
        for dx in range(-16, 17):
            w = gv[y0 + dy:y1 + dy, cv - 110 + dx: cv + 110 + dx]
            if w.shape != t.shape: continue
            w = w - w.mean(); c = (w * t).sum() / (np.sqrt((w * w).sum()) * tn + 1e-9)
            if c > best[0]: best = (c, dx, dy)
    return best


def paste_head(var_path, base_path, cut):
    base, var = Image.open(base_path).convert("RGBA"), Image.open(var_path).convert("RGBA")
    c, dx, dy = head_offset(base, var, cut)
    b = np.array(base).astype(float); v = np.array(var).astype(float)
    out = v.copy()
    W, H = var.width, var.height
    for y in range(0, min(H, cut + dy + FEATHER)):
        k = 1.0 if y < cut + dy - FEATHER else max(0.0, (cut + dy + FEATHER - y) / (2 * FEATHER))
        sy = y - dy
        if not (0 <= sy < H): continue
        row = np.zeros((W, 4))
        for x in range(W):
            sx = x - dx - (W // 2 - base.width // 2)
            if 0 <= sx < base.width: row[x] = b[sy, sx]
        # 預乘透明度再混合，邊緣不發灰
        pa, pb = v[y, :, 3:4] / 255, row[:, 3:4] / 255
        a = pb * k + pa * (1 - k)
        rgb = np.where(a > 0, (row[:, :3] * pb * k + v[y, :, :3] * pa * (1 - k)) / np.maximum(a, 1e-6), 0)
        out[y, :, :3] = rgb; out[y, :, 3:4] = a * 255
    Image.fromarray(out.round().clip(0, 255).astype(np.uint8)).save(var_path, "WEBP", quality=92, method=6)
    return c, dx, dy


# 拼底圖（2026-11-07）：有事問你原來的底圖書舉得高、有點斜，四張變化幀（照著它改出來的）書都放低、放平了一截，翻頁時書上下跳。
# 改成用變化幀拼底圖：左半邊取左手托著書邊的那張、右半邊取右手托著書邊的那張，書脊處 COMPOSE_FEATHER 畫素漸變。頭在 HEAD_FROM 裡已經貼好。
# 表：輸出 -> (左半邊, 右半邊)
COMPOSE = {}   # 有事問你用過（第四輪），翻頁去掉後空著
COMPOSE_FEATHER = 24


def compose_halves(left_path, right_path, dest):
    L, R = Image.open(left_path).convert("RGBA"), Image.open(right_path).convert("RGBA")
    W = max(L.width, R.width)
    def pad(im):
        c = Image.new("RGBA", (W, HEIGHT), (0, 0, 0, 0)); c.paste(im, ((W - im.width) // 2, 0)); return np.array(c).astype(float)
    a, b = pad(L), pad(R)
    f = COMPOSE_FEATHER
    k = np.clip((np.arange(W) - (W // 2 - f)) / (2 * f), 0, 1)[None, :, None]   # 0 = 左半邊那張，1 = 右半邊那張
    pa, pb = a[..., 3:4] / 255, b[..., 3:4] / 255
    al = pa * (1 - k) + pb * k
    rgb = np.where(al > 0, (a[..., :3] * pa * (1 - k) + b[..., :3] * pb * k) / np.maximum(al, 1e-6), 0)
    Image.fromarray(np.concatenate([rgb, al * 255], axis=2).round().clip(0, 255).astype(np.uint8)).save(dest, "WEBP", quality=92, method=6)


def sheet(paths, out):
    """Side-by-side check at the scale the pet shows them: all bottoms on one floor line."""
    ims = [Image.open(p).convert("RGBA") for p in paths]
    gap = 20
    W = sum(i.width for i in ims) + gap * (len(ims) + 1)
    img = Image.new("RGBA", (W, HEIGHT + 60), (205, 225, 205, 255))
    d = ImageDraw.Draw(img)
    x = gap
    for p, i in zip(paths, ims):
        img.alpha_composite(i, (x, 20))
        d.text((x, HEIGHT + 30), os.path.splitext(os.path.basename(p))[0], fill="black")
        x += i.width + gap
    d.line([(0, HEIGHT + 20), (W, HEIGHT + 20)], fill="red")
    img.convert("RGB").save(out)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("source")
    chars = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "characters", "claude")
    ap.add_argument("--out", default=chars)
    ap.add_argument("--sheet")
    ap.add_argument("--only", help="只處理這幾張（輸出名，逗號分隔），例如 --only listening,reading")
    args = ap.parse_args()
    only = set(args.only.split(",")) if args.only else None
    # 碰邊一套的舊原圖（SPRITES）已被 SEQUENCE 取代：同名輸出以 SEQUENCE 為準
    seq_names = {name for name, _, _ in SEQUENCE.values()}
    jobs = [(src, name, factor, specks, None) for src, (name, factor, specks) in SPRITES.items() if name not in seq_names]
    jobs += [(src, name, None, specks, hat) for src, (name, hat, specks) in STANDING.items() if name not in seq_names]
    jobs += [(src, name, scale, anchor, "seq") for src, (name, scale, anchor) in SEQUENCE.items()]
    if only:
        unknown = only - {j[1] for j in jobs}
        if unknown:
            sys.exit(f"unknown: {', '.join(sorted(unknown))}")
        jobs = [j for j in jobs if j[1] in only]
    outputs = []
    for src, name, factor, specks, hat in jobs:
        path = os.path.join(args.source, src)
        if not os.path.exists(path):
            sys.exit(f"missing: {path}")
        im, removed = prepare_anchored(path, factor, specks) if hat == "seq" else prepare(path, factor, specks, hat)
        dest = os.path.join(args.out, name + ".webp")
        im.save(dest, "WEBP", quality=92, method=6)
        outputs.append(dest)
        print(f"{name}: {im.width}x{im.height}, removed {len(removed)} piece(s) {removed}")
    # 頭的來源每次都從底圖的原圖重新處理一份（磁碟上的底圖可能已經被 COMPOSE 換成拼出來的了）
    import tempfile
    heads = {}
    def head_source(base):
        if base not in heads:
            src, (_, scale, anchor) = next((f, v) for f, v in SEQUENCE.items() if v[0] == base)
            im, _ = prepare_anchored(os.path.join(args.source, src), scale, anchor)
            heads[base] = os.path.join(tempfile.mkdtemp(), base + ".webp"); im.save(heads[base], "WEBP", quality=92, method=6)
        return heads[base]
    touched = only or {j[1] for j in jobs}
    for name, (base, cut) in HEAD_FROM.items():
        if name not in touched and base not in touched: continue
        dest = os.path.join(args.out, name + ".webp")
        if os.path.exists(dest):
            c, dx, dy = paste_head(dest, head_source(base), cut)
            print(f"{name}: head from {base} (offset {dx:+d},{dy:+d}, match {c:.2f})")
    for name, (left, right) in COMPOSE.items():
        if not ({name, left, right} & touched): continue
        lp, rp = os.path.join(args.out, left + ".webp"), os.path.join(args.out, right + ".webp")
        if os.path.exists(lp) and os.path.exists(rp):
            dest = os.path.join(args.out, name + ".webp")
            compose_halves(lp, rp, dest)
            # 兩半的頭各自對齊過、可能差一兩個畫素：拼完再貼一次原底圖的頭，臉不會在中線錯開
            cut = next((c for n, (b, c) in HEAD_FROM.items() if b == name), None)
            if cut: paste_head(dest, head_source(name), cut)
            print(f"{name}: composed from {left} (left) + {right} (right), head from the original {name}")
    if args.sheet:
        refs = [os.path.join(chars, n + ".webp") for n in ("idle", "bonk")]
        sheet(refs + outputs, args.sheet)


if __name__ == "__main__":
    main()
