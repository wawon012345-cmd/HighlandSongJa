# A Highland Song の MOD を入れる・外すための小さなインストーラー
# A small installer / uninstaller for A Highland Song mods (prototype, )
#
# 使い方: この .py（または組み立てた .exe）と同じフォルダに mod.json と、入れるファイルを置く。
#   mod.json の項目（files 以外は無くてよい）:
#   title, name       画面の題と、記録に使う名前
#   files             [["このフォルダの中のファイル", "ゲームのフォルダの中の置き場所"], ...]
#   tree              "files" など。このフォルダの中のそのフォルダから、tree_list に書いたファイルだけを、ゲームのフォルダへ同じ形で写す
#   tree_list         [["tree の中の場所", 大きさ, "SHA-256"], ...]。配る版を作るとき tools/make_release.py が書く（2026-12-24 ユーザー指示:
#                     files に置かれたほかのファイルまで写していた → 一覧の物だけ写し、入れる前に大きさと SHA-256 で中身を確かめる）
#   prereqs           BepInEx のあとに入れる物（XUnity・予備のフォントなど）。下の PREREQ の説明
#   settings          入れるときに書く ini / cfg の値 [{"file": ..., "values": [[節, 名前, 値], ...]}]
#   options           ✓ で切り替える設定 [{"label", "help", "file", "section", "key", "on", "off", "default"}]
#   remove_also       外すとき一緒に消す、MOD が遊ぶ間に作るファイル
#   issues_url        問い合わせのページ（あればボタンを出す）
#   open_folders      「フォルダを開く」ボタン [{"label", "path"（ゲームのフォルダからの場所）, "help"}]（入れる・外すのどちらの画面にも出す）
# 入れたファイルは、ゲームのフォルダの BepInEx/HighlandSongMods_installer.json に書いておき、
# 外すときはそこに書いたファイルだけを消す（ほかの MOD やユーザーのファイルには触らない）。
import ctypes, fnmatch, hashlib, json, os, shutil, subprocess, sys, time, zipfile, webbrowser
import tkinter as tk
from tkinter import ttk, filedialog, messagebox

GAME_EXE = "A Highland Song.exe"
GAME_DIR_NAME = "A Highland Song"
BEPINEX_PAGE = "https://github.com/BepInEx/BepInEx/releases"
MANIFEST = "BepInEx/HighlandSongMods_installer.json"
# BepInEx を入れた記録が無いとき、BepInEx を止めるために外すファイル（これでゲームは MOD なしで起動する）
BEPINEX_LOADER = ["winhttp.dll", "doorstop_config.ini", ".doorstop_version"]
HERE = os.path.dirname(sys.executable if getattr(sys, "frozen", False) else os.path.abspath(__file__))
FONT = ("Yu Gothic UI", 10)


# ---------- 画面に関係しない処理（試しやすいように分けてある）
def steam_libraries():
    """Steam のライブラリのフォルダの一覧（レジストリと libraryfolders.vdf から）"""
    roots = []
    try:
        import winreg
        for hive, key in ((winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam"), (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\WOW6432Node\Valve\Steam")):
            try:
                with winreg.OpenKey(hive, key) as k:
                    for v in ("SteamPath", "InstallPath"):
                        try: roots.append(os.path.normpath(winreg.QueryValueEx(k, v)[0]))
                        except OSError: pass
            except OSError: pass
    except ImportError: pass
    roots.append(r"C:\Program Files (x86)\Steam")
    libs = []
    for r in roots:
        if r not in libs: libs.append(r)
        vdf = os.path.join(r, "steamapps", "libraryfolders.vdf")
        if os.path.exists(vdf):
            for line in open(vdf, encoding="utf-8", errors="replace"):
                p = line.strip().split('"')
                if len(p) >= 4 and p[1] == "path":
                    d = os.path.normpath(p[3].replace("\\\\", "\\"))
                    if d not in libs: libs.append(d)
    return libs


def find_game():
    for lib in steam_libraries():
        d = os.path.join(lib, "steamapps", "common", GAME_DIR_NAME)
        if os.path.isfile(os.path.join(d, GAME_EXE)): return d
    return ""


def is_game_dir(d):
    return bool(d) and os.path.isfile(os.path.join(d, GAME_EXE))


def gp(d, rel):
    """ゲームのフォルダの中の場所（rel は / 区切り）"""
    return os.path.join(d, *rel.split("/"))


def bepinex_installed(d):
    return os.path.isfile(os.path.join(d, "winhttp.dll")) and os.path.isfile(os.path.join(d, "BepInEx", "core", "BepInEx.dll"))


def game_running():
    try:
        out = subprocess.run(["tasklist", "/FI", f"IMAGENAME eq {GAME_EXE}", "/NH"], capture_output=True, text=True,
                             creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0)).stdout
        return GAME_EXE.lower() in out.lower()
    except Exception:
        return False


def load_manifest(d):
    p = os.path.join(d, MANIFEST)
    if os.path.exists(p):
        try:
            m = json.load(open(p, encoding="utf-8"))
            m.setdefault("bepinex", []); m.setdefault("mods", {}); m.setdefault("prereqs", {})
            return m
        except Exception: pass
    return {"bepinex": [], "mods": {}, "prereqs": {}}


def save_manifest(d, m):
    p = os.path.join(d, MANIFEST)
    os.makedirs(os.path.dirname(p), exist_ok=True)
    json.dump(m, open(p, "w", encoding="utf-8"), ensure_ascii=False, indent=1)


def safe_names(names):
    for n in names:
        if n.startswith("/") or ".." in n.split("/") or ":" in n: return f"zip の中に、ゲームのフォルダの外を指す名前があります: {n}"
    return None


def check_bepinex_zip(z):
    """BepInEx 5（Windows x64）の zip か確かめる。だめなら理由の文字列、よければ None"""
    names = [n.replace("\\", "/") for n in z.namelist()]
    bad = safe_names(names)
    if bad: return bad
    if "winhttp.dll" not in names:
        # 2026-12-24 ユーザーが Linux 用（BepInEx_linux_x64_…zip）を選んで入らなかった → 何の zip かをはっきり書く
        if any(n.endswith("libdoorstop.dylib") for n in names): return "macOS 用の zip です。Windows 用の BepInEx_win_x64_5.x.x.zip を選んでください"
        if any(n.endswith("libdoorstop.so") for n in names) or "run_bepinex.sh" in names: return "Linux 用の zip です。Windows 用の BepInEx_win_x64_5.x.x.zip を選んでください"
        return "winhttp.dll がありません（BepInEx の Windows 用の zip ではないようです）。BepInEx_win_x64_5.x.x.zip を選んでください"
    if "BepInEx/core/BepInEx.dll" not in names:
        if any(n.startswith("BepInEx/core/BepInEx.Core") for n in names): return "BepInEx 6 の zip のようです。このゲームの MOD は BepInEx 5 用です"
        return "BepInEx/core/BepInEx.dll がありません"
    if "x86" in os.path.basename(getattr(z, "filename", "") or "").lower(): return "32 ビット（x86）用の zip のようです。x64 用を選んでください"
    return None


def extract_zip(d, z):
    """zip の中身をゲームのフォルダへ。戻り値: 新しく置いたファイル（/ 区切り）"""
    added = []
    for info in z.infolist():
        n = info.filename.replace("\\", "/")
        if n.endswith("/"): continue
        dst = gp(d, n)
        existed = os.path.exists(dst)
        os.makedirs(os.path.dirname(dst), exist_ok=True)
        with z.open(info) as src, open(dst, "wb") as out: shutil.copyfileobj(src, out)
        if not existed: added.append(n)
    return added


def install_bepinex(d, zip_path):
    """zip をゲームのフォルダに展開する。戻り値: 展開したファイルの数"""
    with zipfile.ZipFile(zip_path) as z:
        bad = check_bepinex_zip(z)
        if bad: raise ValueError(bad)
        m = load_manifest(d)
        added = extract_zip(d, z)
    os.makedirs(os.path.join(d, "BepInEx", "plugins"), exist_ok=True)
    m["bepinex"] = sorted(set(m.get("bepinex", [])) | set(added))
    m["bepinex_zip"] = os.path.basename(zip_path)
    save_manifest(d, m)
    return len(added)


# ---------- BepInEx のあとに入れる物（PREREQ）
# {"key", "name", "page", "hint"（選ぶファイルの名前の例）, "check"（入っているかを見るファイル）,
#  "kind": "zip"（zip をゲームのフォルダへ展開。"zip_needs" の名前が zip に無ければ断る）
#        | "member"（zip / 7z の中、またはそのファイル自身から "member" の名前のファイルを "to" へ置く）,
#  "remove"（外すとき消す場所。記録が無くてもこれを消す）,
#  "optional": true（入れなくても MOD を入れられる物。2026-12-24 アームドレモンのため）}
def prereq_installed(d, pr):
    return all(os.path.exists(gp(d, c)) for c in pr.get("check", []))


def install_prereq(d, pr, path):
    m = load_manifest(d)
    if pr["kind"] == "zip":
        with zipfile.ZipFile(path) as z:
            names = [n.replace("\\", "/") for n in z.namelist()]
            bad = safe_names(names)
            if bad: raise ValueError(bad)
            miss = [n for n in pr.get("zip_needs", []) if n not in names]
            if miss: raise ValueError(f"この zip には {miss[0]} がありません。{pr.get('hint', '')} を選んでください")
            added = extract_zip(d, z)
    else:
        want = pr["member"]
        dst = gp(d, pr["to"])
        os.makedirs(os.path.dirname(dst), exist_ok=True)
        low = path.lower()
        same_name = lambda n: n.replace("\\", "/").split("/")[-1].lower() == want.lower()   # 大文字・小文字は区別しない（ArmedLemon.TTF など）
        if same_name(path):
            shutil.copyfile(path, dst)
        elif low.endswith(".zip"):
            with zipfile.ZipFile(path) as z:
                hit = [n for n in z.namelist() if same_name(n)]
                if not hit: raise ValueError(f"この zip の中に {want} がありません")
                with z.open(hit[0]) as s, open(dst, "wb") as o: shutil.copyfileobj(s, o)
        elif low.endswith(".7z"):
            import py7zr, tempfile
            with py7zr.SevenZipFile(path) as a:
                hit = [n for n in a.getnames() if same_name(n)]
                if not hit: raise ValueError(f"この 7z の中に {want} がありません")
                with tempfile.TemporaryDirectory() as t:
                    a.extract(path=t, targets=[hit[0]])
                    shutil.copyfile(os.path.join(t, *hit[0].split("/")), dst)
        else:
            raise ValueError(f"{want} か、それの入った zip / 7z を選んでください")
        added = [pr["to"]]
    m["prereqs"][pr["key"]] = sorted(set(m["prereqs"].get(pr["key"], [])) | set(added))
    save_manifest(d, m)
    return added


def remove_paths(d, rels):
    """ファイルを消し、フォルダはまるごと消す。戻り値: 消した場所"""
    gone = []
    for r in rels:
        p = gp(d, r)
        if os.path.isfile(p): os.remove(p); gone.append(r)
        elif os.path.isdir(p): shutil.rmtree(p); gone.append(r + "/")
    return gone


def uninstall_prereq(d, pr):
    m = load_manifest(d)
    gone = remove_paths(d, sorted(set(m["prereqs"].get(pr["key"], [])) | set(pr.get("remove", []))))
    m["prereqs"].pop(pr["key"], None)
    save_manifest(d, m)
    return gone


# ---------- ini / cfg の値を書く（ほかの行はそのまま）
def set_ini(path, values):
    """values: [[節, 名前, 値], ...]。無い節・名前は足す。ファイルが無ければ作る"""
    lines = open(path, encoding="utf-8-sig").read().splitlines() if os.path.exists(path) else []
    for sec, key, val in values:
        start = None
        for i, ln in enumerate(lines):
            if ln.strip().lower() == f"[{sec.lower()}]": start = i; break
        if start is None:
            if lines and lines[-1].strip(): lines.append("")
            lines += [f"[{sec}]", f"{key} = {val}" if path.endswith(".cfg") else f"{key}={val}"]
            continue
        end = len(lines)
        for j in range(start + 1, len(lines)):
            if lines[j].strip().startswith("["): end = j; break
        hit = None
        for j in range(start + 1, end):
            s = lines[j].split("=", 1)
            if len(s) == 2 and s[0].strip().lower() == key.lower() and not lines[j].lstrip().startswith(("#", ";")): hit = j; break
        new = f"{key} = {val}" if path.endswith(".cfg") else f"{key}={val}"
        if hit is not None: lines[hit] = new
        else:
            k = end
            while k > start + 1 and not lines[k - 1].strip(): k -= 1
            lines.insert(k, new)
    os.makedirs(os.path.dirname(path), exist_ok=True)
    open(path, "w", encoding="utf-8", newline="\r\n").write("\n".join(lines) + "\n")


def get_ini(path, sec, key):
    if not os.path.exists(path): return None
    cur = None
    for ln in open(path, encoding="utf-8-sig"):
        s = ln.strip()
        if s.startswith("["): cur = s[1:-1].lower(); continue
        if cur == sec.lower() and "=" in s and not s.startswith(("#", ";")):
            k, v = s.split("=", 1)
            if k.strip().lower() == key.lower(): return v.strip()
    return None


# ---------- MOD 本体
def mod_files(mod):
    """[(このフォルダの中のファイル, ゲームのフォルダの中の置き場所), ...]"""
    out = [tuple(x) for x in mod.get("files", [])]
    t = mod.get("tree")
    if t:
        for rel, _, _ in mod.get("tree_list", []):
            out.append((os.path.join(t, *rel.split("/")), rel))
    return out


MAX_PATH_LEN = 259  # Windows の昔からの上限（260 文字、終わりの印を含む）。これを超えると展開や読み書きに失敗することがある


def longest_path(mod):
    """このフォルダから入れるファイルのうち、いちばん長いパス（文字数, パス）。2026-12-24 ユーザー指示: 長ければ知らせる"""
    ps = [os.path.join(HERE, "mod.json")] + [os.path.join(HERE, src) for src, _ in mod_files(mod)]
    return max((len(p), p) for p in ps)


def file_hash(p):
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for b in iter(lambda: f.read(1 << 20), b""): h.update(b)
    return h.hexdigest()


def check_files(mod, full=True):
    """tree_list と、このフォルダの tree の中を比べる。full=False は大きさだけ（速い）。
    戻り値: (無い, 中身が違う, 一覧に無いファイル)。tree があるのに tree_list が無ければ None"""
    t = mod.get("tree")
    if not t: return [], [], []
    lst = mod.get("tree_list")
    if lst is None: return None
    miss, bad = [], []
    for rel, size, sha in lst:
        p = os.path.join(HERE, t, *rel.split("/"))
        if not os.path.isfile(p): miss.append(rel)
        elif os.path.getsize(p) != size or (full and file_hash(p) != sha): bad.append(rel)
    known = {rel for rel, _, _ in lst}
    root = os.path.join(HERE, t)
    extra = []
    for dp, _, fns in os.walk(root):
        for fn in sorted(fns):
            r = os.path.relpath(os.path.join(dp, fn), root).replace("\\", "/")
            if r not in known: extra.append(r)
    return miss, bad, extra


def install_mod(d, mod, options=None):
    m = load_manifest(d)
    done = []
    for src, dst in mod_files(mod):
        s = os.path.join(HERE, src)
        if not os.path.isfile(s): raise FileNotFoundError(f"インストーラーのフォルダに {src} がありません")
        t = gp(d, dst)
        os.makedirs(os.path.dirname(t), exist_ok=True)
        shutil.copy2(s, t)
        done.append(dst)
    for st in mod.get("settings", []):
        set_ini(gp(d, st["file"]), st["values"])
    for op, on in zip(mod.get("options", []), options or []):
        set_ini(gp(d, op["file"]), [[op["section"], op["key"], op["on"] if on else op["off"]]])
    m["mods"][mod["name"]] = sorted(set(m["mods"].get(mod["name"], [])) | set(done))
    save_manifest(d, m)
    return done


def mod_installed(d, mod):
    fs = mod_files(mod)
    return bool(fs) and all(os.path.isfile(gp(d, dst)) for _, dst in fs)


def uninstall_mod(d, mod):
    """記録と mod.json のファイルを消す。空になったフォルダも消す。戻り値: (消したもの, 残ったフォルダの中のファイル)"""
    m = load_manifest(d)
    rels = set(m["mods"].get(mod["name"], [])) | {dst for _, dst in mod_files(mod)} | set(mod.get("remove_also", []))
    gone = []
    for dst in sorted(rels):
        p = gp(d, dst)
        if os.path.isfile(p): os.remove(p); gone.append(dst)
    # 消したファイルのあったフォルダで、空になったものを消す（BepInEx・plugins・config そのものは残す）
    keep = {gp(d, x) for x in ("BepInEx", "BepInEx/plugins", "BepInEx/config", "BepInEx/core")}
    dirs = sorted({os.path.dirname(gp(d, x)) for x in rels}, key=len, reverse=True)
    left = []
    for top in dirs:
        q = top
        while q.startswith(os.path.join(d, "BepInEx")) and q not in keep and os.path.isdir(q):
            if os.listdir(q): break
            os.rmdir(q); q = os.path.dirname(q)
    for top in {gp(d, x) for x in mod.get("folders", [])}:
        if os.path.isdir(top):
            for dp, _, fns in os.walk(top):
                for fn in fns: left.append(os.path.relpath(os.path.join(dp, fn), d).replace("\\", "/"))
    m["mods"].pop(mod["name"], None)
    save_manifest(d, m)
    return gone, left


def uninstall_bepinex(d):
    """このインストーラーで入れた BepInEx のファイルを消す。記録が無ければ、BepInEx を読み込む 3 つのファイルだけ消して止める。
    戻り値: (消した数, 残したもの, 記録があったか)"""
    m = load_manifest(d)
    files = m.get("bepinex", [])
    recorded = bool(files)
    if not recorded: files = BEPINEX_LOADER
    n = 0
    for f in files:
        p = gp(d, f)
        if os.path.isfile(p): os.remove(p); n += 1
    left = []
    bep = os.path.join(d, "BepInEx")
    if recorded:
        # 空になったフォルダだけ消す（plugins に別の MOD が残っていれば残る）
        for root, dirs, fs in sorted(os.walk(bep), key=lambda t: -len(t[0])):
            if not os.listdir(root) and root != bep: os.rmdir(root)
        m["bepinex"] = []
        if not m["mods"] and not m["prereqs"]:
            try: os.remove(os.path.join(d, MANIFEST))
            except OSError: pass
        else:
            save_manifest(d, m)
    if os.path.isdir(bep):
        for root, dirs, fs in os.walk(bep):
            for f in fs: left.append(os.path.relpath(os.path.join(root, f), d).replace("\\", "/"))
        if not left: os.rmdir(bep)
    return n, left, recorded


# ---------- 画面
class App:
    def __init__(self, root, mod):
        self.root, self.mod = root, mod
        self.prereqs = mod.get("prereqs", [])
        root.title(f"{mod['title']} — インストール")
        root.geometry("980x720")
        try: ctypes.windll.shcore.SetProcessDpiAwareness(1)
        except Exception: pass
        f = ttk.Frame(root, padding=12); f.pack(fill="both", expand=True)
        ttk.Label(f, text=mod["title"], font=("Yu Gothic UI", 14, "bold")).pack(anchor="w")
        ttk.Label(f, text="A Highland Song の非公式 MOD です。上から順にボタンを押してください。（✓ は済んだ手順）", font=FONT).pack(anchor="w", pady=(0, 8))
        self.mode = tk.StringVar(value="install")
        mf = ttk.Frame(f); mf.pack(anchor="w", pady=(0, 6))
        ttk.Radiobutton(mf, text="インストール", value="install", variable=self.mode, command=self.build_steps).pack(side="left")
        ttk.Radiobutton(mf, text="アンインストール", value="uninstall", variable=self.mode, command=self.build_steps).pack(side="left", padx=12)
        self.steps = ttk.Frame(f); self.steps.pack(fill="x")
        self.game = tk.StringVar(value=find_game())
        self.opts = [tk.BooleanVar(value=bool(o.get("default", False))) for o in mod.get("options", [])]
        ttk.Label(f, text="結果").pack(anchor="w", pady=(10, 0))
        self.log = tk.Text(f, height=10, font=FONT, wrap="word", background="#f6f6f2"); self.log.pack(fill="both", expand=True)
        self.read_options()
        self.build_steps()
        self.say("ゲームのフォルダを自動で探しました: " + (self.game.get() or "見つかりませんでした。手順 1 で選んでください。"))
        self.report_files(full=False)
        self.warn_long_path()

    def warn_long_path(self):
        n, p = longest_path(self.mod)
        if n <= MAX_PATH_LEN: return
        msg = (f"このインストーラーのフォルダのパスが長すぎます。\n\n"
               f"いちばん長いファイルのパスが {n} 文字あり、Windows の上限 {MAX_PATH_LEN + 1} 文字を超えています。"
               f"zip の展開やファイルの読み込みに失敗することがあります。\n\n"
               f"zip を C:\\HighlandSongJa のような短いフォルダに展開し直してから、そこのインストーラーを使ってください。\n\n"
               f"今のフォルダ:\n{HERE}（{len(HERE)} 文字）")
        self.say(msg.replace("\n\n", " ").replace("\n", " "))
        self.root.after(200, lambda: messagebox.showwarning("フォルダのパスが長すぎます", msg))

    def report_files(self, full):
        """files の中身を一覧と比べて知らせる。入れてよければ True"""
        t = self.mod.get("tree") or "files"
        if full:
            self.say(f"{t} フォルダのファイルを、一覧の大きさと SHA-256 で確かめています…"); self.root.update()
        r = check_files(self.mod, full)
        if r is None:
            self.say(f"mod.json に {t} の一覧（tree_list）がありません。配布された zip を展開し直してください。"); return False
        miss, bad, extra = r
        show = lambda xs: "、".join(xs[:5]) + (f" ほか {len(xs) - 5} 個" if len(xs) > 5 else "")
        if extra:
            self.say(f"{t} フォルダに、一覧に無いファイルが {len(extra)} 個あります。これはゲームへ写しません: {show(extra)}")
        if miss or bad:
            if miss: self.say(f"{t} フォルダに無いファイルが {len(miss)} 個あります: {show(miss)}")
            if bad: self.say(f"中身が配布したときと違うファイルが {len(bad)} 個あります: {show(bad)}")
            self.say("zip を展開し直してから、もう一度試してください。"); return False
        n = len(self.mod.get("tree_list", []))
        self.say(f"{t} フォルダの {n} 個のファイルを確かめました（{'大きさと SHA-256' if full else '大きさ。入れる前に SHA-256 でも確かめます'}）。問題ありません。")
        return True

    def say(self, s):
        self.log.insert("end", time.strftime("%H:%M:%S ") + s + "\n"); self.log.see("end")

    def row(self, no, text):
        """手順の 1 行（印・説明・ボタンの入れ物）。表の形に並べるので、説明の長さがそろわなくても切れない"""
        mark = ttk.Label(self.steps, text="□", width=2, font=("Yu Gothic UI", 13)); mark.grid(row=self.r, column=0, sticky="nw", pady=3)
        ttk.Label(self.steps, text=f"手順 {no}：{text}", font=FONT).grid(row=self.r, column=1, sticky="nw", padx=(0, 8), pady=3)
        r = ttk.Frame(self.steps); r.grid(row=self.r, column=2, sticky="nw", pady=1)
        self.r += 1
        return r, mark

    def build_steps(self):
        for w in self.steps.winfo_children(): w.destroy()
        self.marks, self.r = {}, 0
        no = 1
        r, self.marks["game"] = self.row(no, "ゲームのフォルダ"); no += 1
        ttk.Entry(r, textvariable=self.game, width=48).pack(side="left", padx=4)
        ttk.Button(r, text="選ぶ", command=self.pick_game).pack(side="left")
        if self.mode.get() == "install":
            r, self.marks["bep"] = self.row(no, "BepInEx 5（x64）をインストール"); no += 1
            ttk.Button(r, text="配布ページを開く", command=lambda: webbrowser.open(BEPINEX_PAGE)).pack(side="left", padx=4)
            ttk.Button(r, text="ダウンロードした zip を選んで入れる", command=self.do_bepinex).pack(side="left")
            for pr in self.prereqs:
                r, self.marks[pr["key"]] = self.row(no, f"{pr['name']} をインストール" + ("（入れなくてもよい）" if pr.get("optional") else "")); no += 1
                ttk.Button(r, text="配布ページを開く", command=lambda u=pr["page"]: webbrowser.open(u)).pack(side="left", padx=4)
                ttk.Button(r, text="ダウンロードしたファイルを選んで入れる", command=lambda p=pr: self.do_prereq(p)).pack(side="left")
                if pr.get("hint"):
                    ttk.Label(self.steps, text="　選ぶもの: " + pr["hint"], font=("Yu Gothic UI", 9), foreground="#555").grid(row=self.r, column=1, columnspan=2, sticky="w"); self.r += 1
                if pr.get("note"):   # 勧める理由など（2026-12-24 ユーザー指示: アームドレモンに「※お勧めです…」）
                    ttk.Label(self.steps, text="　" + pr["note"], font=("Yu Gothic UI", 9), foreground="#a04000", wraplength=560, justify="left").grid(row=self.r, column=1, columnspan=2, sticky="w"); self.r += 1
            r, self.marks["mod"] = self.row(no, f"{self.mod['name']} をインストール"); no += 1
            ttk.Button(r, text="入れる", command=self.do_mod).pack(side="left", padx=4)
            self.option_rows()
        else:
            r, self.marks["mod"] = self.row(no, f"{self.mod['name']} をアンインストール"); no += 1
            ttk.Button(r, text="外す", command=self.undo_mod).pack(side="left", padx=4)
            for pr in reversed(self.prereqs):
                r, self.marks[pr["key"]] = self.row(no, f"{pr['name']} も外す（要らなければ飛ばしてよい）"); no += 1
                ttk.Button(r, text="外す", command=lambda p=pr: self.undo_prereq(p)).pack(side="left", padx=4)
            r, self.marks["bep"] = self.row(no, "BepInEx も外す（ほかの MOD も止まり、ゲームは MOD なしで起動します）"); no += 1
            ttk.Button(r, text="外す", command=self.undo_bepinex).pack(side="left", padx=4)
        self.folder_rows()
        self.refresh()

    def folder_rows(self):
        """MOD が作ったファイル（F11 の記録など）のフォルダを開き、中身を自分で確かめられるように"""
        fs = self.mod.get("open_folders", [])
        if not fs: return
        box = ttk.LabelFrame(self.steps, text="MOD が作ったファイルを確かめる", padding=8)
        box.grid(row=self.r, column=0, columnspan=3, sticky="we", pady=(10, 0)); self.r += 1
        for fo in fs:
            ttk.Button(box, text=fo["label"], command=lambda f=fo: self.open_folder(f)).pack(anchor="w")
            if fo.get("help"):
                ttk.Label(box, text=fo["help"], font=("Yu Gothic UI", 9), foreground="#333", wraplength=900, justify="left").pack(anchor="w", padx=(22, 0), pady=(0, 4))

    def open_folder(self, fo):
        d = self.game.get()
        if not is_game_dir(d):
            messagebox.showwarning("ゲームのフォルダ", f"先に手順 1 で、{GAME_EXE} があるフォルダを選んでください。"); return
        p = gp(d, fo["path"])
        if not os.path.isdir(p):
            # 無ければ、あるところまでさかのぼって開く
            q = p
            while not os.path.isdir(q) and len(q) > len(d): q = os.path.dirname(q)
            self.say(f"{fo['path']} はまだありません（MOD が作ると出ます）。{os.path.relpath(q, d)} を開きます。")
            p = q
        else:
            n = sum(len(fs) for _, _, fs in os.walk(p))
            self.say(f"{fo['path']} を開きます（ファイル {n} 個）。")
        try:
            os.startfile(p)
        except Exception as e:
            self.say(f"開けませんでした: {e}")

    def option_rows(self):
        ops = self.mod.get("options", [])
        if not ops: return
        box = ttk.LabelFrame(self.steps, text="設定（あとからこの画面でいつでも変えられます）", padding=8)
        box.grid(row=self.r, column=0, columnspan=3, sticky="we", pady=(10, 0)); self.r += 1
        for op, var in zip(ops, self.opts):
            ttk.Checkbutton(box, text=op["label"], variable=var, command=lambda o=op, v=var: self.set_option(o, v)).pack(anchor="w")
            if op.get("help"):
                ttk.Label(box, text=op["help"], font=("Yu Gothic UI", 9), foreground="#333", wraplength=900, justify="left").pack(anchor="w", padx=(22, 0), pady=(0, 4))
        if self.mod.get("issues_url"):
            ttk.Button(box, text="問い合わせのページ（GitHub）を開く", command=lambda: webbrowser.open(self.mod["issues_url"])).pack(anchor="w", padx=(22, 0))

    def read_options(self):
        """ゲームの設定ファイルに値があれば、それを ✓ に映す"""
        d = self.game.get()
        if not is_game_dir(d): return
        for op, var in zip(self.mod.get("options", []), self.opts):
            v = get_ini(gp(d, op["file"]), op["section"], op["key"])
            if v is not None: var.set(v.lower() == str(op["on"]).lower())

    def set_option(self, op, var):
        d = self.game.get()
        if not is_game_dir(d) or not mod_installed(d, self.mod):
            self.say(f"設定「{op['label']}」は、手順で MOD を入れるときに書きます。"); return
        set_ini(gp(d, op["file"]), [[op["section"], op["key"], op["on"] if var.get() else op["off"]]])
        self.say(f"設定「{op['label']}」を{'オン' if var.get() else 'オフ'}にしました（{op['file']}）。次にゲームを起動したときから効きます。")

    def refresh(self):
        d = self.game.get()
        ok = is_game_dir(d)
        set_ = lambda k, v: self.marks[k].configure(text="✓" if v else "□", foreground="#1a7f37" if v else "#555")
        set_("game", ok)
        inst = self.mode.get() == "install"
        set_("bep", ok and (bepinex_installed(d) if inst else not bepinex_installed(d)))
        for pr in self.prereqs:
            set_(pr["key"], ok and (prereq_installed(d, pr) if inst else not prereq_installed(d, pr)))
        set_("mod", ok and (mod_installed(d, self.mod) if inst else not mod_installed(d, self.mod)))

    def pick_game(self):
        d = filedialog.askdirectory(title=f"{GAME_EXE} があるフォルダを選んでください")
        if d:
            self.game.set(os.path.normpath(d))
            self.say(("手順 1：ゲームのフォルダを選びました: " if is_game_dir(d) else f"手順 1：このフォルダには {GAME_EXE} がありません: ") + d)
            self.read_options()
        self.refresh()

    def ready(self):
        d = self.game.get()
        if not is_game_dir(d):
            messagebox.showwarning("ゲームのフォルダ", f"先に手順 1 で、{GAME_EXE} があるフォルダを選んでください。"); return None
        if game_running():
            messagebox.showwarning("ゲームが動いています", "ゲームを終了してから、もう一度押してください。"); return None
        return d

    def do_bepinex(self):
        d = self.ready()
        if not d: return
        if bepinex_installed(d) and not messagebox.askyesno("BepInEx", "BepInEx はもう入っています。zip の中身で上書きしますか？"): return
        z = filedialog.askopenfilename(title="BepInEx_win_x64_5.x.x.zip を選んでください", filetypes=[("zip", "*.zip")])
        if not z: return
        try:
            n = install_bepinex(d, z)
            self.say(f"BepInEx：{os.path.basename(z)} を、ゲームのフォルダ（{d}）に展開しました（新しく置いたファイル {n} 個）。")
        except Exception as e:
            self.say(f"BepInEx：入れられませんでした。{e}")
            messagebox.showerror("BepInEx を入れられませんでした", f"{os.path.basename(z)}\n\n{e}")
        self.refresh()

    def do_prereq(self, pr):
        d = self.ready()
        if not d: return
        if not bepinex_installed(d): self.say(f"{pr['name']}：先に BepInEx を入れてください。"); return
        types = [("zip / 7z", "*.zip *.7z"), ("すべて", "*.*")] if pr["kind"] == "member" else [("zip", "*.zip")]
        p = filedialog.askopenfilename(title=f"{pr.get('hint') or pr['name']} を選んでください", filetypes=types)
        if not p: return
        try:
            added = install_prereq(d, pr, p)
            self.say(f"{pr['name']}：{os.path.basename(p)} から入れました（新しく置いたファイル {len(added)} 個）。")
        except Exception as e:
            self.say(f"{pr['name']}：入れられませんでした。{e}")
            messagebox.showerror(f"{pr['name']} を入れられませんでした", f"{os.path.basename(p)}\n\n{e}")
        self.refresh()

    def do_mod(self):
        d = self.ready()
        if not d: return
        if not bepinex_installed(d): self.say("先に BepInEx を入れてください。"); return
        miss = [pr["name"] for pr in self.prereqs if not pr.get("optional") and not prereq_installed(d, pr)]
        if miss: self.say("先に " + "・".join(miss) + " を入れてください。"); return
        if not self.report_files(full=True): return
        try:
            done = install_mod(d, self.mod, [v.get() for v in self.opts])
            self.say(f"{self.mod['name']}：{len(done)} 個のファイルをゲームのフォルダにコピーしました。"
                     + ("設定も書きました。" if self.mod.get("settings") or self.opts else "") + "ゲームを起動すると効きます。")
            for op, v in zip(self.mod.get("options", []), self.opts):
                self.say(f"　設定「{op['label']}」: {'オン' if v.get() else 'オフ'}")
        except Exception as e:
            self.say(f"{self.mod['name']}：入れられませんでした。{e}")
            messagebox.showerror(f"{self.mod['name']} を入れられませんでした", str(e))
        self.refresh()

    def undo_mod(self):
        d = self.ready()
        if not d: return
        gone, left = uninstall_mod(d, self.mod)
        self.say(f"{self.mod['name']}：" + (f"{len(gone)} 個のファイルを消しました。" if gone else "消すファイルはありませんでした（入っていません）。"))
        if left:
            self.say(f"　MOD のフォルダに、このインストーラーが入れていないファイルが {len(left)} 個残っています（例: {left[0]}）。要らなければ手で消してください。")
        self.refresh()

    def undo_prereq(self, pr):
        d = self.ready()
        if not d: return
        if not messagebox.askyesno(pr["name"], f"{pr['name']} を外しますか？（それを使うほかの MOD も動かなくなります）"): return
        gone = uninstall_prereq(d, pr)
        self.say(f"{pr['name']}：" + (f"{'、'.join(gone)} を消しました。" if gone else "消すものはありませんでした。"))
        self.refresh()

    def undo_bepinex(self):
        d = self.ready()
        if not d: return
        if not messagebox.askyesno("BepInEx を外す", "BepInEx を外すと、ほかの MOD も動かなくなります。外しますか？"): return
        try:
            n, left, recorded = uninstall_bepinex(d)
            if recorded:
                self.say(f"BepInEx：このインストーラーで入れた BepInEx のファイル {n} 個を消しました。"
                         + (f"BepInEx フォルダに、ほかのファイル {len(left)} 個（設定・ログ・ほかの MOD）が残っています。要らなければ手で消してください。" if left else ""))
            else:
                self.say(f"BepInEx：このインストーラーで入れた記録が無いので、BepInEx を読み込むファイル（{'・'.join(BEPINEX_LOADER)}）だけを消しました（{n} 個）。"
                         "これでゲームは MOD なしで起動します。BepInEx フォルダは残しています（要らなければ手で消してください）。")
        except Exception as e:
            self.say(f"BepInEx：{e}")
        self.refresh()


def main():
    p = os.path.join(HERE, "mod.json")
    if not os.path.exists(p):
        tk.Tk().withdraw(); messagebox.showerror("mod.json がありません", f"{HERE} に mod.json を置いてください。"); return
    mod = json.load(open(p, encoding="utf-8"))
    root = tk.Tk()
    App(root, mod)
    root.mainloop()


if __name__ == "__main__":
    main()
