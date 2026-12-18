#!/usr/bin/env python3
"""依赖许可证清单检查：核对已解析的 .NET 与 npm 依赖，许可证都在允许清单里。

不引入任何第三方依赖，只用标准库；在仓库根目录运行：

    python3 scripts/check_licenses.py          # 检查并打印清单
    python3 scripts/check_licenses.py --json   # 机器可读输出

数据来源：
  - .NET：各项目 obj/project.assets.json 与 NuGet 缓存里的 .nuspec（先 dotnet restore）
  - 前端：web/package-lock.json（不用 npm install）

允许的许可证（与 Apache-2.0 兼容）：MIT、ISC、BSD-2-Clause、BSD-3-Clause、
Apache-2.0、Unlicense、CC0-1.0、PostgreSQL。其他一律报错并列出包名。
"""
import argparse
import glob
import json
import os
import sys
import xml.etree.ElementTree as ET

ALLOWED = {
    'MIT', 'ISC', 'BSD-2-Clause', 'BSD-3-Clause', 'Apache-2.0',
    'Unlicense', 'CC0-1.0', 'PostgreSQL',
}
# 仅构建期（devDependencies）的包可以放宽到非代码类、不随产物分发的许可证。
# CC-BY-4.0 用于 caniuse-lite 的浏览器支持数据，只在 vite 构建时用到，不进前端产物。
ALLOWED_DEV_ONLY = {'CC-BY-4.0'}
# 少数包只在 nuspec 的 licenseUrl 里写许可证，按已知官方地址映射。
LICENSE_URL_NAMES = {
    'http://opensource.org/licenses/MIT': 'MIT',
    'https://opensource.org/licenses/MIT': 'MIT',
    'http://go.microsoft.com/fwlink/?LinkId=329770': 'MIT',  # .NET Library License（MIT 性质）
    'https://raw.githubusercontent.com/xunit/xunit/master/license.txt': 'Apache-2.0',
}


def nuget_license(folder):
    """从包目录的 .nuspec 或 LICENSE 文件读许可证名。"""
    nuspecs = glob.glob(os.path.join(folder, '*.nuspec'))
    if not nuspecs:
        return None, 'no-nuspec'
    root = ET.parse(nuspecs[0]).getroot()
    ns = {'n': root.tag.split('}')[0].strip('{')} if '}' in root.tag else {}
    find = (lambda tag: root.find('.//n:' + tag, ns)) if ns else (lambda tag: root.find('.//' + tag))
    license_el = find('license')
    if license_el is not None and (license_el.text or '').strip():
        text = (license_el.text or '').strip()
        return text, license_el.attrib.get('type')
    url_el = find('licenseUrl')
    if url_el is not None and (url_el.text or '').strip():
        url = url_el.text.strip()
        return LICENSE_URL_NAMES.get(url, url), 'url'
    return None, 'missing'


def dotnet_packages(root):
    """返回 [(id, version, license, source)]。先收集所有项目的 assets 与缓存目录。"""
    nuget_cache = os.path.expanduser('~/.nuget/packages')
    result = {}
    for assets in glob.glob(os.path.join(root, '**', 'obj', 'project.assets.json'), recursive=True):
        try:
            with open(assets, encoding='utf-8') as handle:
                data = json.load(handle)
        except (OSError, json.JSONDecodeError):
            continue
        for target in (data.get('targets') or {}).values():
            for name in target:
                if '/' not in name:
                    continue  # 项目自身
                package_id, version = name.split('/', 1)
                if package_id.lower().startswith('simyard'):
                    continue
                key = (package_id, version)
                if key in result:
                    continue
                folder = os.path.join(nuget_cache, package_id.lower(), version)
                license_name, source = nuget_license(folder) if os.path.isdir(folder) else (None, 'not-restored')
                result[key] = (license_name, source)
    return [(pid, ver, lic, src) for (pid, ver), (lic, src) in sorted(result.items())]


def npm_packages(root):
    """返回 [(name, version, license, devOnly)]，来自 web/package-lock.json。"""
    lock = os.path.join(root, 'web', 'package-lock.json')
    if not os.path.isfile(lock):
        return []
    with open(lock, encoding='utf-8') as handle:
        data = json.load(handle)
    result = []
    for name, meta in (data.get('packages') or {}).items():
        if not name.startswith('node_modules/'):
            continue
        result.append((name[len('node_modules/'):], meta.get('version', ''), meta.get('license'),
                       bool(meta.get('dev'))))
    return sorted(result)


def normalize(license_name, folder=None):
    """把表达式、URL 或许可证文件归一成许可证名。

    nuspec 的 license 元素为 type=file 时写的是包内文件名，要读文件首行才知道是哪一种。
    SPDX 表达式（如 'EPL-2.0 OR BSD-3-Clause'）逐项拆出来判断。
    """
    if not license_name:
        return []
    text = str(license_name).strip()
    if text in ALLOWED or text in ALLOWED_DEV_ONLY:
        return [text]
    if text.lower().startswith('http'):
        return [LICENSE_URL_NAMES.get(text, text)]
    if folder and os.path.isfile(os.path.join(folder, text)):
        # nuspec 里写的是 LICENSE 文件名：读首行认许可证。
        with open(os.path.join(folder, text), encoding='utf-8', errors='replace') as handle:
            first = handle.readline().strip()
        for name in list(ALLOWED) + list(ALLOWED_DEV_ONLY):
            if name.lower() in first.lower() or (name == 'MIT' and 'mit license' in first.lower()):
                return [name]
        return [first[:60]]
    # SPDX 表达式：'OR' 取满足清单的分支，'AND' 要全部满足，这里保守地全部列出。
    tokens = [token.strip().strip('()') for token in text.replace(' OR ', ' ').replace(' AND ', ' ').split()]
    return [token for token in tokens if token]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--root', default='.', help='仓库根目录')
    parser.add_argument('--json', action='store_true', help='输出 JSON 清单')
    args = parser.parse_args()
    root = os.path.abspath(args.root)

    dotnet = dotnet_packages(root)
    npm = npm_packages(root)
    inventory, violations = [], []

    nuget_cache = os.path.expanduser('~/.nuget/packages')
    for package_id, version, license_name, source in dotnet:
        folder = os.path.join(nuget_cache, package_id.lower(), version)
        names = normalize(license_name, os.path.isdir(folder) and folder or None)
        allowed = bool(names) and all(name in ALLOWED for name in names)
        inventory.append({'ecosystem': 'nuget', 'name': package_id, 'version': version,
                          'license': '/'.join(names) or license_name, 'source': source, 'allowed': allowed})
        if not allowed:
            violations.append(f'nuget {package_id} {version}: {license_name!r} ({source})')

    for name, version, license_name, dev_only in npm:
        names = normalize(license_name)
        pool = ALLOWED | (ALLOWED_DEV_ONLY if dev_only else set())
        allowed = bool(names) and all(name in pool for name in names)
        inventory.append({'ecosystem': 'npm', 'name': name, 'version': version,
                          'license': license_name, 'source': 'package-lock.json',
                          'devOnly': dev_only, 'allowed': allowed})
        if not allowed:
            violations.append(f'npm {name} {version}: {license_name!r} ({"dev" if dev_only else "runtime"})')

    if args.json:
        print(json.dumps(inventory, ensure_ascii=False, indent=2))
    else:
        for item in inventory:
            mark = 'ok ' if item['allowed'] else 'BAD'
            print(f"[{mark}] {item['ecosystem']:6} {item['name']:48} {item['version']:18} {item['license']}")
        counts = {}
        for item in inventory:
            counts[(item['ecosystem'], item['license'])] = counts.get((item['ecosystem'], item['license']), 0) + 1
        print()
        for (ecosystem, license_name), count in sorted(counts.items()):
            print(f"{ecosystem:6} {str(license_name):20} {count}")

    if violations:
        print('\n许可证不在允许清单里：', file=sys.stderr)
        for line in violations:
            print('  ' + line, file=sys.stderr)
        return 1
    return 0


if __name__ == '__main__':
    sys.exit(main())
