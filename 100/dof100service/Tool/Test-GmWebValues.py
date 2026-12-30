"""Exercise the shipped GM overview in Chromium. All HTTP is fulfilled locally, including writes."""
import os
from pathlib import Path
from urllib.parse import urlsplit
from uuid import UUID

from playwright.sync_api import sync_playwright, expect


ROOT = Path(os.environ.get("GM_TEST_WEBROOT") or Path(__file__).resolve().parents[1] / "Server" / "GmWeb").resolve()


def test_overview():
    roles = [dict(id=n, accountId=1, classId=1, name=f"Test {n}", level=8, experience=10,
                  revision="12", cera=3200, gold=100, online=False) for n in (1, 2)]
    writes, errors, failures = [], [], []
    # The existing owner API accepts cera deltas. The original GM uses target balances.
    status = dict(configured=True, serverRunning=True, databaseAvailable=True, gmApi="ready", nativeEditing=False,
                  onlineAdminReady=True, onlineMailReady=True)
    responses = {
        "setup": {"configured": True, "launcherManaged": True},
        "status": status, "characters": roles, "accounts": [{"accountId": 1}],
        "capabilities": {"items": [], "maximumLevel": 100, "maximumCera": 2147483647},
        "equipment": {"items": [], "total": 0}, "item-labels": {}
    }

    def intercept(route):
        req = route.request
        path = urlsplit(req.url).path
        if req.method != "GET":
            writes.append((path, req.post_data_json, req.headers.get("x-gm-request")))
            if failures:
                code, reason, message = failures.pop(0)
                return route.fulfill(status=code, json={"reason": reason, "error": message})
            return route.fulfill(json={"message": "OK"})
        if path.startswith("/api/"):
            fallback = [] if path.endswith(("/inventory", "/mail")) else {}
            return route.fulfill(json=responses.get(path[5:], fallback))
        file = (ROOT / (path.lstrip("/") or "index.html")).resolve()
        if ROOT in file.parents and file.is_file():
            return route.fulfill(path=file)
        return route.fulfill(status=404, body="")

    with sync_playwright() as pw:
        browser = pw.chromium.launch(channel=os.environ.get("GM_TEST_BROWSER_CHANNEL") or None)
        page = browser.new_page(service_workers="block")
        page.set_default_timeout(5000)
        page.route("**/*", intercept)
        page.on("pageerror", lambda error: errors.append(str(error)))
        page.goto("http://127.0.0.1/")
        charge = page.locator("#cera-form button[type=submit]")
        level = page.locator("#level-form button[type=submit]")
        def wait_idle():
            page.wait_for_function("!DNF100GMContext.getStatus().busy")

        # 角色就绪后再分别测试服务不可写和弹窗未打开，避免依赖加载中的按钮状态。
        page.wait_for_function("window.DNF100GMContext?.getCharacter()?.id===1")
        for ready in (False, True):
            status["onlineAdminReady"] = ready
            page.evaluate("applyStatus", status)
            for kind in ("gold", "exp"):
                metric = page.locator(f".arad-metric[data-tone={kind}]")
                if ready:
                    expect(metric).to_be_enabled()
                else:
                    expect(metric).to_be_disabled()
                page.locator(f"#{kind}-form").evaluate("form => form.requestSubmit()")
            wait_idle()
            assert not writes
        page.locator(".arad-metric[data-tone=cera]").click()
        status["onlineAdminReady"] = False
        page.evaluate("applyStatus", status)
        expect(charge).to_be_disabled()
        page.locator("#cera").fill("1000")
        page.locator("#cera-form").evaluate("form => form.requestSubmit()")
        assert not writes
        status["onlineAdminReady"] = True
        page.evaluate("applyStatus", status)
        expect(charge).to_be_enabled()
        expect(page.locator("#cera-form .hint")).to_contain_text("增加的点券数量")
        expect(page.get_by_role("button", name="刷新角色状态")).to_be_hidden()
        for invalid in ["-1", "0", "0.5", "2147483647"]:
            page.locator("#cera").fill(invalid)
            charge.click()
            assert not writes
        page.locator("#cera").fill("1000")
        expect(page.locator("#cera-form .hint")).to_contain_text("3200")
        failures.append((503, "unconfirmed", "Readback unavailable"))
        page.locator("#cera-form").evaluate("form => {form.requestSubmit(); form.requestSubmit()}")
        expect(page.locator("#cera-form .arad-value-response")).to_contain_text("未能确认")
        charge.click()
        expect(charge).to_be_hidden()
        wait_idle()
        assert len(writes) == 2 and writes[0] == writes[1]
        path, body, header = writes[0]
        assert (path, header) == ("/api/characters/1/cera", "1")
        assert body["amount"] == 1000 and "value" not in body and UUID(body["requestId"]).int
        for role, target in [(1, 100), (2, 1)]:
            if role == 2:
                roles[1]["online"] = True
                page.evaluate("refresh()")
                page.evaluate("DNF100GMContext.selectCharacter(2)")
            page.locator(".arad-metric[data-tone=level]").click()
            expect(level).to_be_enabled()
            expect(page.locator("#level-form .hint")).to_contain_text("累计经验")
            page.locator("#level").fill("101")
            level.click()
            expect(level).to_be_visible()
            page.locator("#level").fill(str(target))
            level.click()
            expect(level).to_be_hidden()
            wait_idle()
            path, body, header = writes[-1]
            assert (path, header) == (f"/api/characters/{role}/level", "1")
            assert body["value"] == target and "amount" not in body and UUID(body["requestId"]).int
        assert len(writes) == 4
        page.locator(".arad-metric[data-tone=cera]").click()
        page.locator("#cera").fill("500")
        for rejection in [(409, "gm_in_dungeon", "角色在副本中"), (409, "gm_switching", "角色切换中"),
                          (403, "forbidden", "未授权")]:
            failures.append(rejection)
            charge.click()
            expect(page.locator("#cera-form .arad-value-response")).to_have_text(rejection[-1])
            expect(charge).to_be_visible()
        charge.click()
        expect(charge).to_be_hidden()
        wait_idle()
        assert len(writes) == 8 and all(p == "/api/characters/2/cera" for p, _, _ in writes[4:])
        assert len({body["requestId"] for _, body, _ in writes[4:]}) == 4
        assert not errors, errors
        browser.close()


if __name__ == "__main__":
    test_overview()
    print("GM character overview UI: PASS")
