#!/usr/bin/env python3
"""打 Nexus 发布包（只用玩家自己的 AI 接口）。

python3 -I tools/pack.py         → release/AIStardewValley-<版本>-Nexus.zip
python3 -I tools/pack.py nexus   → release/AIStardewValley-<版本>-Nexus.zip

打完会执行全量合规检查：没有别的 mod、没有嵌套压缩包；DLL 里没有账号、使用统计、服务器推送的类型和字样；
语言文件与 author 资源里没有违规词条和外链。任何一项不过就不出包。
发布包不带别人的 mod（The Stardew Squad、小偷 Mod 等让玩家自己去装）。
"""
import json, os, re, shutil, subprocess, sys, tempfile, zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC = os.path.join(ROOT, 'src')
MOD = os.path.join(SRC, 'AISV.Mod')
DOTNET = os.environ.get('DOTNET', shutil.which('dotnet') or os.path.expanduser('~/.dotnet/dotnet'))
GAME = os.environ.get('GAME', os.path.expanduser('~/aisv-game'))

# DLL 里不该出现的类型名/错误码（UTF-8 或 UTF-16LE）和界面字样（字符串常量是 UTF-16LE）。
NEXUS_TYPES = [
    'ServerAccount', 'UsageReporter', 'ServerContentService', 'AccountPage', 'AccountPrompt', 'PromoPage', 'PrivacyPage',
    'CompleteSupport', 'ReportClick', 'MachineId', 'ShareUsageStats', 'ServerChatModel', 'aisv/content', 'X-AISV',
    'ServerContent', 'SupportTask', 'SupportMail', 'PromoItem', 'ExternalLink', 'ConfirmLink',
    'aisv_insufficient_balance', 'aisv_session_invalid', 'aisv_banned', 'aisv_maintenance', 'aisv_global_cap',
]
NEXUS_WORDS = [
    '额度', '账号', '登录', '充值', '推广', 'AI星露谷服务器',
    '支持作者', '支持一下', '打开就算完成', '1464326733', '本群群号',
    'Support the Author', 'AISV server', 'AI Stardew Valley server',
]
NEXUS_I18N_ZH = ('额度', '账号', '登录', '充值', 'AI星露谷服务器', '支持作者', '支持一下', '打开就算完成')
NEXUS_I18N_EN = ('Support the Author', 'AISV server', 'AI Stardew Valley server', 'The Stardew Squad')
NEXUS_I18N_ALL = ('Stardew Squad', 'AISV server', '1464326733', '本群群号')
NEXUS_FORBIDDEN_KEYS = ('commissionsPage.src.support', 'promo.confirm', 'promo.open', 'promo.cancel')
NEXUS_FORBIDDEN_KEY_PREFIXES = ('commissionsPage.support',)
AUTHOR_LINK_RE = re.compile(r'https?://|store\.steampowered\.com|steam://|discord\.gg|qm\.qq\.com', re.IGNORECASE)


def fail(msg):
    print('不出包：' + msg)
    sys.exit(1)


def build(out):
    # PathMap：调试信息里不带开发机的目录。
    cmd = [DOTNET, 'build', os.path.join(MOD, 'AISV.Mod.csproj'), '-c', 'Release', '-p:GamePath=' + GAME,
           '-p:OutDir=' + out + '/', '-p:PathMap=' + ROOT + '=AIStardewValley',
           '-v', 'q', '-nologo', '-clp:ErrorsOnly']
    r = subprocess.run(cmd)
    if r.returncode != 0:
        fail('构建失败')
    for junk in ('config.json', 'Data', 'debug'):
        p = os.path.join(out, junk)
        if os.path.isdir(p):
            shutil.rmtree(p)
        elif os.path.exists(p):
            os.remove(p)


def check_nexus(out):
    for dp, dn, fn in os.walk(out):
        for f in fn:
            if f.lower().endswith(('.zip', '.rar', '.7z')):
                fail('发布包里有嵌套压缩包：' + f)
            if f == 'manifest.json' and os.path.abspath(dp) != os.path.abspath(out):
                fail('发布包里夹了别的 mod：' + os.path.relpath(dp, out))
    for f in os.listdir(out):
        if f.endswith('.dll'):
            b = open(os.path.join(out, f), 'rb').read()
            for t in NEXUS_TYPES:
                if t.encode('utf-8') in b or t.encode('utf-16-le') in b:
                    fail(f'{f} 里有 {t}')
            for w in NEXUS_WORDS:
                if w.encode('utf-16-le') in b:
                    fail(f'{f} 里有字样“{w}”')
    i18n = os.path.join(out, 'i18n')
    i18n_files = [f for f in sorted(os.listdir(i18n)) if f.endswith('.json')]
    for f in i18n_files:
        p = os.path.join(i18n, f)
        data = json.load(open(p, encoding='utf-8-sig'))
        for k, v in data.items():
            if k in NEXUS_FORBIDDEN_KEYS or any(k.startswith(pre) for pre in NEXUS_FORBIDDEN_KEY_PREFIXES):
                fail(f'{f} 里还有未剔除的键 {k}')
            if not isinstance(v, str):
                continue
            vl = v.lower()
            for w in NEXUS_I18N_ALL:
                if w.lower() in vl:
                    fail(f'{f} 的 {k} 里还有“{w}”：{v[:60]}')
            if f == 'zh.json':
                for w in NEXUS_I18N_ZH:
                    if w in v:
                        fail(f'zh.json 的 {k} 里还有“{w}”：{v[:60]}')
            elif f == 'default.json':
                for w in NEXUS_I18N_EN:
                    if w.lower() in vl:
                        fail(f'default.json 的 {k} 里还有“{w}”：{v[:60]}')
    # 检查 assets/author/ 与 assets/author.json 不带任何外链，且 assets/ 下无异常 .dat。
    assets_dir = os.path.join(out, 'assets')
    if os.path.isdir(assets_dir):
        for dp, _, fn in os.walk(assets_dir):
            for f in sorted(fn):
                if f.lower().endswith('.dat'):
                    fail('assets 里有未清理的数据文件：' + os.path.relpath(os.path.join(dp, f), out))
    author_targets = []
    author_dir = os.path.join(out, 'assets', 'author')
    if os.path.isdir(author_dir):
        for dp, _, fn in os.walk(author_dir):
            for f in sorted(fn):
                if f.lower().endswith(('.json', '.txt', '.md')):
                    author_targets.append(os.path.join(dp, f))
    author_json = os.path.join(out, 'assets', 'author.json')
    if os.path.isfile(author_json):
        author_targets.append(author_json)
    for p in author_targets:
        text = open(p, encoding='utf-8-sig').read()
        m = AUTHOR_LINK_RE.search(text)
        if m:
            fail(f'{os.path.relpath(p, out)} 里有外链“{m.group(0)}”')
    print(f'Nexus 合规检查通过（已校验 {len(i18n_files)} 个语言文件）。')


def main():
    if len(sys.argv) > 2 or (len(sys.argv) == 2 and sys.argv[1].lower() != 'nexus'):
        print(__doc__)
        sys.exit(2)
    version = json.load(open(os.path.join(MOD, 'manifest.json'), encoding='utf-8-sig'))['Version']
    stage = tempfile.mkdtemp(prefix='aisv-pack-')
    out = os.path.join(stage, 'AIStardewValley')
    build(out)
    check_nexus(out)
    os.makedirs(os.path.join(ROOT, 'release'), exist_ok=True)
    dest = os.path.join(ROOT, 'release', f'AIStardewValley-{version}-Nexus.zip')
    with zipfile.ZipFile(dest, 'w', zipfile.ZIP_DEFLATED) as z:
        for dp, dn, fn in os.walk(out):
            for f in sorted(fn):
                full = os.path.join(dp, f)
                z.write(full, os.path.relpath(full, stage))
    shutil.rmtree(stage)
    print('出包：' + os.path.relpath(dest, ROOT))


if __name__ == '__main__':
    main()
