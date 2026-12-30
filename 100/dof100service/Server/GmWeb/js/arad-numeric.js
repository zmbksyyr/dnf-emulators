"use strict";
window.GmNumeric = (() => {
    const selector = "input[type=number]:not([data-no-slider])";
    const bindings = new WeakMap(), owners = new WeakMap();
    const dialog = GmUI.modal();
    dialog.className = "arad-number-dialog";
    dialog.setAttribute("aria-labelledby", "arad-number-title");
    dialog.innerHTML = `<form>
        <header class="arad-dialog-head">
            <h2 id="arad-number-title">调整数值</h2>
            <button type="button" data-cancel aria-label="关闭数值编辑">×</button>
        </header>
        <p class="hint">应用后回到原表单，确认其他选项再保存。</p>
        <label>目标数值<input type="number" id="arad-number-value" required></label>
        <p class="arad-number-error" role="status"></p>
        <footer class="arad-dialog-actions">
            <button type="button" class="secondary" data-cancel>取消</button>
            <button type="submit">应用数值</button>
        </footer>
    </form>`;
    document.body.append(dialog);
    const draft = dialog.querySelector("input");
    const characterId = () => window.DNF100GMContext?.getCharacter()?.id;
    const locked = input => input.matches(":disabled") || input.readOnly;
    const label = input => input.getAttribute("aria-label") ||
        input.labels?.[0]?.firstChild?.textContent?.trim() ||
        input.closest("form")?.querySelector("h3")?.textContent || "调整数值";
    let source = null, ownerId;

    function bounds(input) {
        const min = input.min === "" ? 0 : Number(input.min), max = Number(input.max);
        if (!input.max || !Number.isFinite(min) || !Number.isFinite(max) || max <= min) return null;
        const step = input.step === "any" ? 0.01 : Number(input.step);
        return {min, max, step:Number.isFinite(step) && step > 0 ? step : 1};
    }
    function assign(input, value) {
        input.value = String(value);
        input.dispatchEvent(new Event("input", {bubbles:true}));
        input.dispatchEvent(new Event("change", {bubbles:true}));
    }
    function detach(input) {
        const binding = bindings.get(input);
        if (!binding) return;
        const {host, inline} = binding;
        owners.delete(host);
        bindings.delete(input);
        if (inline) {
            input.removeEventListener("input", syncRange);
            input.removeEventListener("change", syncRange);
            GmUI.widget(null, host);
        }
        host.remove();
    }
    function syncRange(event) {
        enhance(event.currentTarget);
    }
    function bind(input, inline) {
        const host = inline ? GmUI.el("div","arad-range vb-ui")
            : GmUI.button("滑块调整", () => open(input), "arad-number-open secondary");
        const binding = {host, inline, owner:characterId()};
        if (inline) {
            input.addEventListener("input", syncRange);
            input.addEventListener("change", syncRange);
            binding.change = value => {
                if (!input.isConnected || !host.isConnected || locked(input) ||
                    bindings.get(input) !== binding || !input.closest("section[data-gm-modal][open]") ||
                    binding.owner !== characterId() || !input.matches(selector)) return;
                const range = bounds(input);
                if (!range || range.min !== binding.min || range.max !== binding.max || range.step !== binding.step) {
                    enhance(input);
                    return;
                }
                assign(input, value);
            };
        } else host.setAttribute("aria-label","滑块调整：" + label(input));
        bindings.set(input,binding);
        owners.set(host,input);
        return binding;
    }
    function enhance(input) {
        const range = input.isConnected && input.matches(selector) && bounds(input);
        const parent = input.closest("section[data-gm-modal]");
        // 隐藏的表单不创建滑块，打开时再读取业务控制器写入的当前值。
        if (!range || (parent && !parent.open)) return detach(input);
        if (!input.hasAttribute("aria-label")) input.setAttribute("aria-label", label(input));
        const inline = !!parent;
        if (bindings.get(input)?.inline !== inline) detach(input);
        const binding = bindings.get(input) || bind(input, inline);
        const anchor = inline ? input.closest("label") || input : input;
        if (binding.host.parentNode !== anchor.parentNode) anchor.after(binding.host);
        const disabled = locked(input);
        if (!inline) {
            if (binding.host.disabled !== disabled) binding.host.disabled = disabled;
            return;
        }
        // input 和 change 通常成对触发，数值没变时保留正在拖动的滑块。
        const value = Number.isFinite(input.valueAsNumber) ? input.valueAsNumber : range.min;
        const props = {...range, value, quickCounts:input.dataset.quickCounts, label:label(input), disabled:disabled || binding.owner !== characterId()};
        if (Object.keys(props).every(key=>binding[key] === props[key])) return;
        Object.assign(binding, props);
        GmUI.widget("range", binding.host, {...props, change:binding.change});
    }

    function copyBounds(input) {
        for (const key of ["min","max","step"]) if (draft[key] !== input[key]) draft[key] = input[key];
    }
    function canApply() {
        return source?.isConnected && source.matches(selector) && !locked(source) &&
            ownerId === characterId() && !!bounds(source);
    }
    function open(input) {
        if (!input?.isConnected || input === draft || !input.matches(selector) || locked(input) || !bounds(input)) return;
        source = input;
        ownerId = characterId();
        if (bindings.get(draft)?.owner !== ownerId) detach(draft);
        dialog.querySelector("h2").textContent = label(input);
        draft.setAttribute("aria-label", label(input));
        copyBounds(input);
        draft.value = input.value;
        if (!dialog.open) GmUI.openModal(dialog);
        enhance(draft);
        draft.focus();
    }
    dialog.querySelectorAll("[data-cancel]").forEach(button => button.onclick = () => GmUI.closeModal(dialog));
    dialog.querySelector("form").onsubmit = event => {
        event.preventDefault();
        if (!dialog.open || !canApply()) return GmUI.closeModal(dialog);
        const input = source;
        copyBounds(input);
        if (!draft.reportValidity()) return;
        assign(input, draft.value);
        GmUI.closeModal(dialog);
        input.focus();
    };
    document.addEventListener("dnf100:character-selected", () => {
        if (dialog.open && ownerId !== characterId()) GmUI.closeModal(dialog);
    });
    dialog.addEventListener("close", () => { if (!dialog.open) source = null; });

    // 首次扫描一次，后续仅跟踪局部增删、输入属性变化及弹窗开合。
    const pending = new Set();
    let frame = 0;
    function collect(root) {
        if (root.nodeType !== Node.ELEMENT_NODE) return;
        if (owners.has(root)) pending.add(owners.get(root));
        else if (root instanceof HTMLInputElement) {
            if (bindings.has(root) || root.matches(selector)) pending.add(root);
        } else if (root.childElementCount && !root.matches("button,svg,select,option,.arad-range")) {
            for (const node of root.querySelectorAll(selector + ",.arad-range,.arad-number-open")) {
                const input = owners.get(node) || node;
                if (input instanceof HTMLInputElement) pending.add(input);
            }
        }
    }
    function flush() {
        frame = 0;
        if (dialog.open && pending.has(source)) {
            if (canApply()) { copyBounds(source); enhance(draft); }
            else GmUI.closeModal(dialog);
        }
        for (const input of pending) enhance(input);
        pending.clear();
    }
    document.querySelectorAll(selector).forEach(enhance);
    new MutationObserver(records => {
        for (const record of records) {
            const target = record.target;
            if (record.type === "attributes") {
                if (target instanceof HTMLInputElement || target.hasAttribute("data-gm-modal") ||
                    target instanceof HTMLFieldSetElement) collect(target);
            } else {
                for (const child of record.removedNodes) collect(child);
                for (const child of record.addedNodes) collect(child);
            }
        }
        if (pending.size && !frame) frame = requestAnimationFrame(flush);
    }).observe(document.body, {
        subtree:true, childList:true, attributes:true,
        attributeFilter:["min","max","step","disabled","readonly","open","value","type","data-no-slider"]
    });
    return {enhance, open};
})();
