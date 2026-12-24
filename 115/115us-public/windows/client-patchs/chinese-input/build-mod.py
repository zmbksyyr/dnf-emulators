#!/usr/bin/env python3
"""把 client-patchs/chinese-input 的产物打成 schema 2 四层 mod 包。

包结构：
    chinese-input-<版本>.zip
      mod.json                 组织文件（根）
      README.md
      client/ChineseLocalization.dll

DLL 由 build-probe.cmd 用 MSVC 构建；本脚本只负责算 size/sha256 并打包，
所以在开发机上不需要 Go/Python 之外的依赖。
"""

import hashlib
import json
import os
import sys
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
DIST = os.path.join(HERE, "dist")
DLL = os.path.join(DIST, "ChineseInputProbe.dll")
STAGE = os.path.join(DIST, "staging")
README = os.path.join(HERE, "CANDIDATE-README.md")
INI = os.path.join(HERE, "chinese-input.ini")

MOD_ID = "qol.chinese-input-probe"
VERSION = "2.4.3-candidate"
# 插件形态：落位到宿主的插件目录，由 qol.client-host 加载。
PLUGIN_DIR = ".115us-mods"
PLUGIN_NAME = "ChineseInputProbe.dll"
INI_NAME = "chinese-input.ini"


def sha256_of(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def main():
    if not os.path.isfile(DLL):
        print("FAIL: 先跑 build-probe.cmd 生成 dist/ChineseInputProbe.dll", file=sys.stderr)
        return 1
    if not os.path.isfile(INI):
        print("FAIL: 缺少 chinese-input.ini（插件开关）", file=sys.stderr)
        return 1
    size = os.path.getsize(DLL)
    digest = sha256_of(DLL)
    ini_size = os.path.getsize(INI)
    ini_digest = sha256_of(INI)

    manifest = {
        "schema": 2,
        "id": MOD_ID,
        "version": VERSION,
        "name": "线路文本统一 UTF-8 与中文角色名（B-1 + 审查门字节修复，2.4.3 候选）",
        "author": "DFO 115us",
        "description": (
            "2.4.3 修正布局切换消息：wParam=字符集，lParam=游戏UI线程真实HKL，仅通知游戏窗口。保留2.4.2中文名修复和 result_char=1 模式："
            "校验客户端代码后，在原生组字结束处理之后同步提交 WM_CHAR；"
            "encoding_guard=1 可限定修复编辑插入处 CP437 无法表示中文的校验。"
            "candidate_close=1 在组字结束且无新组字时补齐原生候选关闭通知。"
            "encoding_trace=1 仅记录转码前后及调用栈，不修复发送问号。"
            "chat_encoding=1 对实机确认的聊天正文收发调用栈采用CP936，其他转换不改。"
            "同一开关下，独立校验活动标题调用链，仅对已核对的Boost标题使用UTF8解码。"
            "启动安装并随解包重试，另在原生标题缓存赋值前修复精确乱码标题，不依赖API栈匹配。"
            "chat_history在九个分页均禁用类型3时恢复普通页记录；chat_font_cn采用原生中文字号布局。"
            "B-1：wire_codepage=65001 把客户端线路文本码页全局(0xF0FC530)钉成 UTF-8，"
            "allow_cjk_name=1 取消角色名审查门的码页不可用与窄字节0x81..0xFE两条规则，"
            "name_diag=1 回报现值、审查门返回值与两张禁止字节表；"
            "钉住后 chat_encoding/encoding_guard/event_title 三个 CP936 补丁自动抑制，避免二次编码。"
            "2.4.2 修复：neutralize_charset_gate=1 的替换字节更正为 xor al,al; ret —— 原字节"
            "（xor al,0xC0）恒返非 0，是该门 13 处调用点里全部当作「非法」的判定，2.4.0/2.4.1"
            " 实机中文名被拒的直接原因；同时 name_diag=1 新增 5 字符黑名单(0x222FF0)与语言/字体"
            "谓词(0x2230F0)两个只读诊断钩（预算提到 64 次），按钮流程 5CHAR→PRED→GATE 三道可直接定出"
            "是哪一道拒的。本版已合入聊天字号表回退（chat_font_fallback，未知码页改用 US 八档表），"
            "无需再单独安装 2.4.1。中文角色名的推荐开关组合：allow_cjk_name=1 + "
            "allow_locale_rejected_name=1 + neutralize_charset_gate=1（后两个默认 0，须手动开）。"
            "本包必须与服务端 DFO_WIRE_TEXT_UTF8=1 同批启用，只翻一侧会打坏公会名、誓约记录、"
            "频道脚本、装扮提示与好友文本；回滚是把两个开关置0并重启游戏与服务端。"
            "未运行实机测试，字体字形一致性与中文角色名仍待验收。"
        ),
        "permissions": ["client.file.write"],
        "requires": ["qol.client-host"],
        "layers": {
            "client": {
                "ops": [
                    {
                        "kind": "file.replace" if "--replace-existing" in sys.argv else "file.add",
                        "target": "%s/%s" % (PLUGIN_DIR, PLUGIN_NAME),
                        "source": "client/" + PLUGIN_NAME,
                        "size": size,
                        "sha256": digest,
                        "note": (
                            "客户端唯一可自动加载的槽位由 qol.client-host 占用，本探针作为它的插件运行。"
                            "开关文件 chinese-input.ini 由插件首次运行时自己生成（不随包落位），"
                            "新增包使用file.add；--replace-existing包使用file.replace并由modkit备份旧DLL。"
                        ),
                    }
                ]
            }
        },
    }

    os.makedirs(STAGE, exist_ok=True)
    os.makedirs(os.path.join(STAGE, "client"), exist_ok=True)
    with open(os.path.join(STAGE, "mod.json"), "w", encoding="utf-8", newline="\n") as f:
        json.dump(manifest, f, ensure_ascii=False, indent=2)
        f.write("\n")
    with open(os.path.join(STAGE, "client", PLUGIN_NAME), "wb") as f:
        f.write(open(DLL, "rb").read())
    with open(os.path.join(STAGE, "client", INI_NAME), "wb") as f:
        f.write(open(INI, "rb").read())
    if os.path.isfile(README):
        with open(os.path.join(STAGE, "README.md"), "wb") as f:
            f.write(open(README, "rb").read())

    suffix = "-replace-existing" if "--replace-existing" in sys.argv else ""
    out = os.path.join(DIST, "chinese-input-%s%s.zip" % (VERSION, suffix))
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
        z.write(os.path.join(STAGE, "mod.json"), "mod.json")
        z.write(os.path.join(STAGE, "client", PLUGIN_NAME), "client/" + PLUGIN_NAME)
        z.write(os.path.join(STAGE, "client", INI_NAME), "client/" + INI_NAME)
        if os.path.isfile(os.path.join(STAGE, "README.md")):
            z.write(os.path.join(STAGE, "README.md"), "README.md")

    print("mod     : %s" % MOD_ID)
    print("dll     : %s (%d bytes, sha256 %s)" % (DLL, size, digest))
    print("ini     : %s (%d bytes, sha256 %s)" % (INI, ini_size, ini_digest))
    print("zip     : %s (%d bytes)" % (out, os.path.getsize(out)))
    return 0


if __name__ == "__main__":
    sys.exit(main())
