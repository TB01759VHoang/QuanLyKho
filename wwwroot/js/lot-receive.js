const MAX_CENTS = 999999999999999999n;
export class ReceiptInputError extends Error {
    constructor(message, field = null) { super(message); this.name = "ReceiptInputError"; this.field = field; }
}
export function quantityCents(value, field = null, allowComma = false) {
    if (typeof value !== "string") throw new ReceiptInputError("Số lượng phải là chuỗi thập phân chính xác.", field);
    const text = value.trim();
    if (!(allowComma ? /^\d+(?:[.,]\d{1,2})?$/ : /^\d+(?:\.\d{1,2})?$/).test(text))
        throw new ReceiptInputError("Nhập lượng không âm, tối đa hai chữ số thập phân; không dùng dấu hàng nghìn.", field);
    const [whole, fraction = ""] = text.replace(",", ".").split(".");
    if (whole.length > 18) throw new ReceiptInputError("Số lượng vượt miền đơn vị cơ sở.", field);
    const cents = BigInt(whole) * 100n + BigInt(fraction.padEnd(2, "0"));
    if (cents > MAX_CENTS) throw new ReceiptInputError("Số lượng vượt miền đơn vị cơ sở.", field);
    return cents;
}
export function decimalString(cents) {
    if (typeof cents !== "bigint" || cents < 0n || cents > MAX_CENTS) throw new ReceiptInputError("Lượng cơ sở không hợp lệ.");
    return `${cents / 100n}.${(cents % 100n).toString().padStart(2, "0")}`;
}
export function displayQuantity(value) {
    const [whole, fraction] = decimalString(quantityCents(value)).split(".");
    const digits = fraction.replace(/0+$/, "");
    return whole.replace(/\B(?=(\d{3})+(?!\d))/g, ".") + (digits ? "," + digits : "");
}
export function requestGuid(value) {
    if (typeof value !== "string" || !/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value) || /^0{8}-0{4}-0{4}-0{4}-0{12}$/.test(value))
        throw new ReceiptInputError("Mã yêu cầu không phải GUID hợp lệ.", "recovery");
    return value.toLowerCase();
}
export function newRequestGuid(provider = globalThis.crypto) {
    if (typeof provider?.randomUUID === "function") return requestGuid(provider.randomUUID());
    if (typeof provider?.getRandomValues !== "function") throw new ReceiptInputError("Trình duyệt không cung cấp nguồn ngẫu nhiên an toàn để tạo mã yêu cầu.");
    const bytes = provider.getRandomValues(new Uint8Array(16)); bytes[6] = (bytes[6] & 15) | 64; bytes[8] = (bytes[8] & 63) | 128;
    const hex = [...bytes].map(x => x.toString(16).padStart(2, "0")).join("");
    return requestGuid(`${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`);
}
export function originKey(value) {
    if (typeof value !== "string" || !/^[1-9]\d{0,18}$/.test(value) || BigInt(value) > 9223372036854775807n)
        throw new ReceiptInputError("Khóa nguồn lô không hợp lệ; tải lại phiếu để đối soát.");
    return value;
}
function integerId(value) { if (!Number.isSafeInteger(value) || value <= 0 || value > 2147483647) throw new ReceiptInputError("Khóa phiếu hoặc dòng nhận không hợp lệ."); return value; }
export function validatePreview(preview, transferId) {
    if (!preview || preview.transferId !== integerId(transferId) || preview.status !== "IN_TRANSIT" || !Number.isInteger(preview.revision) || preview.revision < 0 || preview.revision >= 2147483647
        || !/^[a-f0-9]{64}$/i.test(preview.sourceVersion) || !/^[a-f0-9]{16}$/i.test(preview.policyVersion) || !/^\d{4}-\d{2}-\d{2}$/.test(preview.warehouseDate)
        || typeof preview.csrfToken !== "string" || !preview.csrfToken || typeof preview.canConfirmLoss !== "boolean" || !Array.isArray(preview.lines) || preview.lines.length < 1 || preview.lines.length > 50 || !Array.isArray(preview.origins) || preview.origins.length > 500)
        throw new ReceiptInputError("Tiến độ máy chủ không đầy đủ hoặc không thuộc phiếu này. Dừng để kiểm tra.");
    const lines = new Map(), origins = new Set(), sums = new Map();
    for (const line of preview.lines) {
        integerId(line.transferDetailId);
        if (lines.has(line.transferDetailId) || typeof line.isTracked !== "boolean") throw new ReceiptInputError("Dòng nhận máy chủ bị trùng hoặc sai ngữ cảnh.");
        const q = Object.fromEntries(["shipped", "received", "lost", "pending"].map(k => [k, quantityCents(line[k])]));
        if (q.shipped !== q.received + q.lost + q.pending) throw new ReceiptInputError("Tiến độ dòng native chưa khớp; dừng đối soát.");
        lines.set(line.transferDetailId, line); sums.set(line.transferDetailId, { shipped: 0n, received: 0n, lost: 0n, pending: 0n });
    }
    for (const origin of preview.origins) {
        originKey(origin.shipmentItemId);
        if (origins.has(origin.shipmentItemId) || !lines.get(origin.transferDetailId)?.isTracked || typeof origin.lotCode !== "string") throw new ReceiptInputError("Nguồn lô bị trùng hoặc không thuộc dòng tracked.");
        const q = Object.fromEntries(["shipped", "received", "lost", "pending"].map(k => [k, quantityCents(origin[k])]));
        if (q.shipped !== q.received + q.lost + q.pending) throw new ReceiptInputError("Tiến độ nguồn lô chưa khớp; dừng đối soát.");
        for (const k of Object.keys(q)) sums.get(origin.transferDetailId)[k] += q[k];
        origins.add(origin.shipmentItemId);
    }
    for (const line of lines.values()) if (line.isTracked)
        for (const k of ["shipped", "received", "lost", "pending"]) if (sums.get(line.transferDetailId)[k] !== quantityCents(line[k])) throw new ReceiptInputError("Tổng tiến độ từng lô khác dòng native; không tự suy diễn nguồn.");
    return preview;
}
export function buildIntent(preview, transferId, id, inputs, note) {
    validatePreview(preview, transferId);
    id = requestGuid(id); note = note.trim();
    if (note.length > 250) throw new ReceiptInputError("Ghi chú tối đa 250 ký tự.", "note");
    const totals = new Map(preview.lines.map(x => [x.transferDetailId, { quantity: 0n, lost: 0n }])), lots = [];
    const pair = (key, pending) => {
        const input = inputs.get(key) ?? { quantity: "0", lost: "0" };
        const quantity = quantityCents(input.quantity, `${key}:quantity`, true), lost = quantityCents(input.lost, `${key}:lost`, true);
        if (lost > 0n && !preview.canConfirmLoss) throw new ReceiptInputError("Chỉ quản lý có phạm vi cả hai kho mới xác nhận mất.", `${key}:lost`);
        if (quantity + lost > quantityCents(pending)) throw new ReceiptInputError("Tổng nhận và mất vượt phần còn trên đường của chính nguồn này.", `${key}:quantity`);
        return { quantity, lost };
    };
    for (const origin of preview.origins) {
        const p = pair(`lot:${origin.shipmentItemId}`, origin.pending), total = totals.get(origin.transferDetailId);
        total.quantity += p.quantity; total.lost += p.lost;
        if (p.quantity + p.lost > 0n) lots.push({ shipmentItemId: origin.shipmentItemId, quantity: decimalString(p.quantity), lostQuantity: decimalString(p.lost) });
    }
    const nativeLines = []; let partial = false;
    for (const line of preview.lines) {
        const p = line.isTracked ? totals.get(line.transferDetailId) : pair(`native:${line.transferDetailId}`, line.pending);
        const pending = quantityCents(line.pending);
        if (p.quantity + p.lost > pending) throw new ReceiptInputError("Tổng nhận/mất theo lô vượt pending của dòng native.");
        if (p.quantity + p.lost < pending || p.lost > 0n) partial = true;
        if (p.quantity + p.lost > 0n) nativeLines.push({ transferDetailId: line.transferDetailId, quantity: decimalString(p.quantity), lostQuantity: decimalString(p.lost) });
    }
    if (!nativeLines.length) throw new ReceiptInputError("Nhập ít nhất một lượng nhận hoặc mất trước khi lưu.");
    if (nativeLines.length > 50 || lots.length > 500) throw new ReceiptInputError("Vượt giới hạn một đợt: 50 dòng native và 500 nguồn lô.");
    if (partial && !note) throw new ReceiptInputError("Cần ghi chú khi nhận thiếu hoặc xác nhận mất, kể cả dòng chưa theo lô.", "note");
    return { requestId: id, expectedRevision: preview.revision, sourceVersion: preview.sourceVersion, policyVersion: preview.policyVersion, warehouseDate: preview.warehouseDate, nativeLines, lots, note: note || null };
}
export function validateStatus(data, id, transferId) {
    if (!data || requestGuid(data.requestId) !== requestGuid(id) || data.transferId !== integerId(transferId)) throw new ReceiptInputError("Trạng thái không thuộc mã và phiếu cần đọc.");
    if (data.state === "missing") {
        if (data.revision !== null || data.postingId !== null || data.transferReceiptId !== null) throw new ReceiptInputError("Trạng thái missing có dữ liệu mâu thuẫn.");
    } else if (data.state === "saved" || data.state === "posted") {
        integerId(data.revision);
        if (data.state === "saved") {
            if (data.postingId !== null || data.transferReceiptId !== null) throw new ReceiptInputError("Trạng thái saved có mã ghi sổ mâu thuẫn.");
        } else { originKey(data.postingId); integerId(data.transferReceiptId); }
    } else throw new ReceiptInputError("Chưa có trạng thái chắc chắn; không tự gửi lại.");
    return data;
}
export class ReceiptFlow {
    constructor(transferId) { this.transferId = integerId(transferId); this.phase = "editing"; this.body = null; this.saveConfirmed = false; this.result = null; }
    prepare(payload) {
        if (this.phase !== "editing") throw new ReceiptInputError("Yêu cầu hiện tại đã khóa; đọc lại trạng thái trước thao tác khác.");
        requestGuid(payload.requestId); this.body = JSON.stringify(payload); this.phase = "prepared";
    }
    get requestId() { return this.body ? JSON.parse(this.body).requestId : null; }
    beginSave() {
        if (!["prepared", "retry-save"].includes(this.phase)) throw new ReceiptInputError("Chỉ thử lưu lại sau khi đọc đúng mã yêu cầu chưa có draft.");
        this.phase = "saving"; return this.body;
    }
    saved(data) {
        if (this.phase !== "saving" || requestGuid(data.requestId) !== this.requestId || data.transferId !== this.transferId || data.revision !== JSON.parse(this.body).expectedRevision + 1 || typeof data.alreadySaved !== "boolean")
            throw new ReceiptInputError("Phản hồi lưu không khớp intent. Giữ nguyên mã và đối soát.");
        this.saveConfirmed = true; this.phase = "unconfirmed";
    }
    beginPost() {
        if (this.phase !== "saved") throw new ReceiptInputError("Cần đọc lại trạng thái saved trước khi ghi sổ.");
        this.phase = "posting"; return JSON.stringify({ requestId: this.requestId });
    }
    posted(data) {
        if (this.phase !== "posting" || requestGuid(data.requestId) !== this.requestId || data.transferId !== this.transferId || typeof data.alreadyPosted !== "boolean") throw new ReceiptInputError("Kết quả ghi sổ chưa xác minh được.");
        originKey(data.postingId); integerId(data.transferReceiptId); this.result = data; this.phase = "posted";
    }
    uncertain() { if (this.body && this.phase !== "posted") this.phase = "unconfirmed"; }
    observe(data) {
        if (!this.body) throw new ReceiptInputError("Không có intent gốc để xác minh thao tác ghi tiếp theo.");
        validateStatus(data, this.requestId, this.transferId);
        if (data.state === "missing") {
            if (this.saveConfirmed) throw new ReceiptInputError("Trạng thái mâu thuẫn với biên nhận đã lưu; dừng đối soát.");
            this.phase = "retry-save";
        } else {
            if (data.revision !== JSON.parse(this.body).expectedRevision + 1) throw new ReceiptInputError("Revision đọc lại khác intent gốc.");
            if (data.state === "saved") {
                if (this.phase === "posted") throw new ReceiptInputError("Trạng thái saved mâu thuẫn với kết quả đã ghi; dừng đối soát.");
                this.saveConfirmed = true; this.phase = "saved";
            } else {
                if (this.result && (this.result.postingId !== data.postingId || this.result.transferReceiptId !== data.transferReceiptId)) throw new ReceiptInputError("Mã ghi sổ đọc lại khác biên nhận trước; dừng đối soát.");
                this.saveConfirmed = true; this.result = data; this.phase = "posted";
            }
        }
        return this.phase;
    }
}

function mountReceipt(root) {
    const find = selector => root.querySelector(selector), api = root.dataset.api, transferId = Number(root.dataset.transferId);
    const target = new URL(api, window.location.href);
    if (target.origin !== window.location.origin) throw new ReceiptInputError("Đường nhận lô phải thuộc ứng dụng hiện tại.");
    const load = find("[data-lot-load]"), save = find("[data-lot-save]"), post = find("[data-lot-post]"), check = find("[data-lot-check]"), recovery = find("[data-lot-recovery]");
    const note = find("[data-lot-note]"), status = find("[data-lot-status]"), error = find("[data-lot-error]"), editor = find("[data-lot-editor]"), rows = find("[data-lot-rows]");
    const labels = new Map(JSON.parse(find("[data-lot-labels]").textContent).map(x => [x.id, x]));
    const flow = new ReceiptFlow(transferId), fields = new Map(); let preview = null, busy = false, manualBlocked = false;
    const node = (tag, text, className = "") => { const n = document.createElement(tag); n.textContent = text; if (className) n.className = className; return n; };
    function controls() {
        load.disabled = busy || manualBlocked || (flow.body !== null && flow.phase !== "posted");
        save.disabled = busy || manualBlocked || !preview || !["editing", "retry-save"].includes(flow.phase);
        save.textContent = flow.phase === "retry-save" ? "Thử lưu lại đúng mã và nội dung cũ" : "Lưu nháp đợt nhận";
        post.disabled = busy || manualBlocked || flow.phase !== "saved"; check.disabled = busy; recovery.disabled = busy;
        for (const input of fields.values()) input.disabled = busy || manualBlocked || flow.body !== null;
        note.disabled = busy || manualBlocked || flow.body !== null;
        root.setAttribute("aria-busy", String(busy));
    }
    function clearError() {
        error.hidden = true; error.replaceChildren();
        for (const n of root.querySelectorAll(".lot-inline-error")) n.remove();
        for (const input of [...fields.values(), note, recovery]) {
            input.removeAttribute("aria-invalid");
            if (input === note) input.setAttribute("aria-describedby", "lot-note-help");
            else if (input === recovery) input.removeAttribute("aria-describedby");
            else input.setAttribute("aria-describedby", "lot-amount-help");
        }
    }
    function showError(e) {
        clearError(); error.hidden = false; error.append(node("h2", "Chưa thể tiếp tục", "h5"));
        const input = e.field === "note" ? note : e.field === "recovery" ? recovery : fields.get(e.field);
        if (input) {
            const link = node("a", e.message); link.href = `#${input.id}`; link.addEventListener("click", event => { event.preventDefault(); input.focus(); }); error.append(link);
            const message = node("p", e.message, "lot-inline-error"); message.id = `${input.id}-error`; input.after(message); input.setAttribute("aria-invalid", "true"); input.setAttribute("aria-describedby", `${input.getAttribute("aria-describedby") || ""} ${message.id}`.trim());
        } else error.append(node("p", e.message));
        error.focus();
    }
    async function request(path, init = {}) {
        const abort = new AbortController(), timer = setTimeout(() => abort.abort(), 30000);
        try {
            const response = await fetch(api + path, { credentials: "same-origin", cache: "no-store", redirect: "error", signal: abort.signal, ...init });
            const data = await response.json().catch(() => null);
            if (!response.ok) throw new ReceiptInputError(data?.detail || data?.title || "Máy chủ chưa xác nhận được kết quả. Giữ mã yêu cầu và đọc lại trạng thái.");
            if (!data) throw new ReceiptInputError("Phản hồi thiếu dữ liệu; chưa được coi là thành công.");
            return data;
        } catch (e) { if (e instanceof ReceiptInputError) throw e; throw new ReceiptInputError("Mất kết nối hoặc quá thời gian chờ. Giữ nguyên mã và nội dung; đọc lại trạng thái trước thử tiếp."); }
        finally { clearTimeout(timer); }
    }
    function addInput(parent, key, label) {
        const wrap = node("div", ""), input = document.createElement("input"), fieldLabel = node("label", label, "form-label");
        input.id = "lot-" + key.replaceAll(":", "-"); input.type = "text"; input.inputMode = "numeric"; input.dataset.wholeNumber = ""; input.pattern = "[0-9]+"; input.value = "0"; input.maxLength = 16; input.autocomplete = "off"; input.className = "form-control"; input.setAttribute("aria-describedby", "lot-amount-help");
        fieldLabel.htmlFor = input.id; fields.set(key, input); wrap.append(fieldLabel, input); parent.append(wrap);
    }
    function render(p) {
        rows.replaceChildren(); fields.clear();
        find("[data-lot-clock]").textContent = `Ngày địa phương kho đích: ${p.warehouseDate}. Phiên bản nháp ${p.revision}. Đơn vị cơ sở.`;
        for (const line of p.lines) {
            const label = labels.get(line.transferDetailId);
            if (!label) throw new ReceiptInputError("Dòng phiếu đã đổi; tải lại toàn bộ trang để đọc đúng sản phẩm.");
            const section = node("section", "", "lot-line"); section.append(node("h2", label.product, "h5"), node("p", `Ô đích: ${label.to} · Còn trên đường: ${displayQuantity(line.pending)}`));
            if (line.isTracked) {
                for (const origin of p.origins.filter(x => x.transferDetailId === line.transferDetailId)) {
                    const fieldset = document.createElement("fieldset"); fieldset.className = "border rounded p-3 mb-2";
                    fieldset.append(node("legend", `Lô ${origin.lotCode}`, "float-none w-auto px-1 fs-6"), node("p", `Nguồn ${origin.shipmentItemId} · Còn: ${displayQuantity(origin.pending)} · Hạn: ${origin.expiryDate || "Không có"}`, "text-muted lot-identity"));
                    if (quantityCents(origin.pending) > 0n) {
                        const inputs = node("div", "", "lot-inputs"); addInput(inputs, `lot:${origin.shipmentItemId}:quantity`, `Thực nhận lô ${origin.lotCode}`);
                        if (p.canConfirmLoss) addInput(inputs, `lot:${origin.shipmentItemId}:lost`, `Thất lạc lô ${origin.lotCode}`); fieldset.append(inputs);
                    } else fieldset.append(node("p", "Nguồn lô này đã được đối chiếu hết."));
                    section.append(fieldset);
                }
            } else if (quantityCents(line.pending) > 0n) {
                section.append(node("p", "Dòng này không theo dõi lô; vẫn tính vào tiến độ hoàn tất.", "text-muted"));
                const inputs = node("div", "", "lot-inputs"); addInput(inputs, `native:${line.transferDetailId}:quantity`, `Thực nhận ${label.product}`);
                if (p.canConfirmLoss) addInput(inputs, `native:${line.transferDetailId}:lost`, `Thất lạc ${label.product}`); section.append(inputs);
            }
            rows.append(section);
        }
        editor.hidden = false;
    }
    function intentSummary() {
        const payload = JSON.parse(flow.body), list = find("[data-lot-summary]"); list.replaceChildren();
        for (const line of payload.nativeLines) list.append(node("li", `${labels.get(line.transferDetailId)?.product || `Dòng ${line.transferDetailId}`}: nhận ${displayQuantity(line.quantity)}, mất ${displayQuantity(line.lostQuantity)}`));
        list.append(node("li", `Ghi chú: ${payload.note || "Không có"}`)); find("[data-lot-request]").textContent = flow.requestId; recovery.value = flow.requestId; find("[data-lot-intent]").hidden = false;
    }
    async function readStatus() {
        const id = requestGuid(recovery.value.trim());
        if (!flow.body || id !== flow.requestId) manualBlocked = true;
        const data = validateStatus(await request(`/Requests/${encodeURIComponent(id)}`), id, transferId);
        if (!flow.body || id !== flow.requestId) {
            status.textContent = `Kết quả đọc: ${data.state}${data.postingId ? ` · Ghi sổ ${data.postingId}` : ""}. Không có intent gốc trong trang này; đối soát trước thao tác ghi.`;
            return;
        }
        flow.observe(data); manualBlocked = false;
        status.textContent = flow.phase === "posted" ? `Đã ghi sổ ${flow.result.postingId}, biên bản ${flow.result.transferReceiptId}. Không ghi lại đợt này.`
            : flow.phase === "saved" ? "Đã xác minh nháp lưu đúng mã. Kiểm tra nội dung rồi chủ động xác nhận ghi sổ."
            : "Chưa thấy yêu cầu tại thời điểm đọc. Chỉ thử lại cùng mã và cùng nội dung đang khóa; không tạo mã mới.";
    }
    async function act(action, write = false) {
        if (busy) return; busy = true; clearError(); controls();
        try { await action(); }
        catch (e) { if (write) flow.uncertain(); showError(e instanceof ReceiptInputError ? e : new ReceiptInputError("Chưa xác minh được dữ liệu. Dừng để kiểm tra mã yêu cầu.")); }
        finally { busy = false; controls(); }
    }
    load.addEventListener("click", () => act(async () => {
        if (flow.body) { window.location.reload(); return; }
        preview = null; editor.hidden = true; rows.replaceChildren(); fields.clear(); note.value = "";
        status.textContent = "Đang tải nguồn lô và tiến độ từ máy chủ…";
        const p = validatePreview(await request(""), transferId); render(p); preview = p;
        const native = document.querySelector("[data-native-transfer-receive]"); if (native && p.origins.length) native.hidden = true;
        status.textContent = "Đã tải nguồn. Nhập số thực nhận; chưa lưu hoặc ghi sổ.";
    }));
    save.addEventListener("click", () => act(async () => {
        if (flow.phase === "editing") {
            const inputs = new Map();
            for (const [key, input] of fields) {
                if (!/^\d+$/.test(input.value.trim())) throw new ReceiptInputError("Nhập số nguyên không âm, không dùng dấu thập phân.", key);
                const split = key.lastIndexOf(":"), group = key.slice(0, split), name = key.slice(split + 1); if (!inputs.has(group)) inputs.set(group, { quantity: "0", lost: "0" }); inputs.get(group)[name] = input.value;
            }
            const payload = buildIntent(preview, transferId, newRequestGuid(), inputs, note.value); flow.prepare(payload); intentSummary();
        }
        const body = flow.beginSave(); controls(); status.textContent = "Đang lưu nháp; giữ nguyên mã yêu cầu…";
        const data = await request("/Draft", { method: "POST", headers: { "Content-Type": "application/json", "RequestVerificationToken": preview.csrfToken }, body });
        flow.saved(data); await readStatus();
    }, true));
    post.addEventListener("click", () => act(async () => {
        const body = flow.beginPost(); controls(); status.textContent = "Đang ghi sổ; không đóng hoặc gửi lại khi chưa rõ kết quả…";
        const data = await request("/Post", { method: "POST", headers: { "Content-Type": "application/json", "RequestVerificationToken": preview.csrfToken }, body });
        flow.posted(data); status.textContent = `Đã ghi sổ ${data.postingId}, biên bản ${data.transferReceiptId}. Mở phiếu mới nhất để đối chiếu.`;
    }, true));
    check.addEventListener("click", () => act(readStatus)); controls();
}
if (typeof document !== "undefined") for (const root of document.querySelectorAll("[data-lot-receive]")) mountReceipt(root);
