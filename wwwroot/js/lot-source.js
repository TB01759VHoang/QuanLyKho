const MAX = 999999999999999999n, AGG = 9999999999999999999999999999n;
export class SourceInputError extends Error { constructor(message, field = null) { super(message); this.name = "SourceInputError"; this.field = field; } }
export function cents(value, field = null, comma = false, aggregate = false) {
    if (typeof value !== "string") throw new SourceInputError("Lượng phải là chuỗi thập phân chính xác.", field);
    const text = comma ? value.trim() : value;
    if (!(comma ? /^\d+(?:[.,]\d{1,2})?$/ : /^(?:0|[1-9]\d*)(?:\.\d{1,2})?$/).test(text) || text.length > 30)
        throw new SourceInputError("Nhập lượng không âm, tối đa hai số thập phân; không dùng dấu hàng nghìn.", field);
    const [whole, fraction = ""] = text.replace(",", ".").split(".");
    const result = BigInt(whole) * 100n + BigInt(fraction.padEnd(2, "0"));
    if (result > (aggregate ? AGG : MAX)) throw new SourceInputError("Lượng vượt miền đơn vị cơ sở.", field);
    return result;
}
export function amount(value) {
    if (typeof value !== "bigint" || value < 0n || value > MAX) throw new SourceInputError("Lượng cơ sở không hợp lệ.");
    return `${value / 100n}.${(value % 100n).toString().padStart(2, "0")}`;
}
export function display(value, aggregate = false) {
    const n = cents(value, null, false, aggregate), whole = (n / 100n).toString();
    const fraction = (n % 100n).toString().padStart(2, "0").replace(/0+$/, "");
    return whole.replace(/\B(?=(\d{3})+(?!\d))/g, ".") + (fraction ? "," + fraction : "");
}
function id(value) { if (!Number.isSafeInteger(value) || value <= 0 || value > 2147483647) throw new SourceInputError("Khóa phiếu/lô/ô không hợp lệ."); return value; }
function hex(value, length) { return typeof value === "string" && value.length === length && /^[0-9a-f]+$/i.test(value); }
function day(value) { return typeof value === "string" && /^[0-9]{4}-[0-9]{2}-[0-9]{2}$/.test(value) && value.slice(0, 4) !== "0000" && !Number.isNaN(Date.parse(value + "T00:00:00Z")) && new Date(value + "T00:00:00Z").toISOString().slice(0, 10) === value; }
export function guid(value) {
    if (typeof value !== "string" || !/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value) || /^0{8}-0{4}-0{4}-0{4}-0{12}$/.test(value)) throw new SourceInputError("Mã yêu cầu phải là GUID hợp lệ.", "recovery");
    return value.toLowerCase();
}
export function newGuid(provider = globalThis.crypto) {
    if (typeof provider?.randomUUID === "function") return guid(provider.randomUUID());
    if (typeof provider?.getRandomValues !== "function") throw new SourceInputError("Không có nguồn ngẫu nhiên an toàn để tạo mã yêu cầu.");
    const bytes = provider.getRandomValues(new Uint8Array(16)); bytes[6] = (bytes[6] & 15) | 64; bytes[8] = (bytes[8] & 63) | 128;
    const h = [...bytes].map(x => x.toString(16).padStart(2, "0")).join(""); return guid(`${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`);
}
function posting(value) { if (typeof value !== "string" || !/^[1-9]\d{0,18}$/.test(value) || BigInt(value) > 9223372036854775807n) throw new SourceInputError("Mã ghi sổ phải là bigint dương chính xác."); return value; }
const key = (location, product, lot) => `${location}:${product}:${lot}`;

// This ASCII-only digest compares a public client-intent envelope, never authenticates a user.
// No TLS/WebCrypto assumption is needed for inventory clients on an existing intranet.
export function sha256Ascii(text) {
    if (typeof text !== "string" || text.length > 262144 || /[^\x00-\x7f]/.test(text)) throw new SourceInputError("Envelope đối chiếu không hợp lệ.");
    const k = [0x428a2f98,0x71374491,0xb5c0fbcf,0xe9b5dba5,0x3956c25b,0x59f111f1,0x923f82a4,0xab1c5ed5,0xd807aa98,0x12835b01,0x243185be,0x550c7dc3,0x72be5d74,0x80deb1fe,0x9bdc06a7,0xc19bf174,0xe49b69c1,0xefbe4786,0x0fc19dc6,0x240ca1cc,0x2de92c6f,0x4a7484aa,0x5cb0a9dc,0x76f988da,0x983e5152,0xa831c66d,0xb00327c8,0xbf597fc7,0xc6e00bf3,0xd5a79147,0x06ca6351,0x14292967,0x27b70a85,0x2e1b2138,0x4d2c6dfc,0x53380d13,0x650a7354,0x766a0abb,0x81c2c92e,0x92722c85,0xa2bfe8a1,0xa81a664b,0xc24b8b70,0xc76c51a3,0xd192e819,0xd6990624,0xf40e3585,0x106aa070,0x19a4c116,0x1e376c08,0x2748774c,0x34b0bcb5,0x391c0cb3,0x4ed8aa4a,0x5b9cca4f,0x682e6ff3,0x748f82ee,0x78a5636f,0x84c87814,0x8cc70208,0x90befffa,0xa4506ceb,0xbef9a3f7,0xc67178f2];
    const bytes = new Uint8Array(Math.ceil((text.length + 9) / 64) * 64); for (let i = 0; i < text.length; i++) bytes[i] = text.charCodeAt(i);
    bytes[text.length] = 128; const view = new DataView(bytes.buffer); view.setUint32(bytes.length - 8, Math.floor(text.length * 8 / 4294967296)); view.setUint32(bytes.length - 4, text.length * 8);
    const h = [0x6a09e667,0xbb67ae85,0x3c6ef372,0xa54ff53a,0x510e527f,0x9b05688c,0x1f83d9ab,0x5be0cd19], w = new Uint32Array(64), r = (n, b) => (n >>> b) | (n << (32 - b));
    for (let offset = 0; offset < bytes.length; offset += 64) {
        for (let i = 0; i < 16; i++) w[i] = view.getUint32(offset + 4 * i);
        for (let i = 16; i < 64; i++) { const a = w[i - 15], b = w[i - 2]; w[i] = (w[i - 16] + (r(a, 7) ^ r(a, 18) ^ (a >>> 3)) + w[i - 7] + (r(b, 17) ^ r(b, 19) ^ (b >>> 10))) >>> 0; }
        let [a,b,c,d,e,f,g,z] = h;
        for (let i = 0; i < 64; i++) { const t = (z + (r(e, 6) ^ r(e, 11) ^ r(e, 25)) + ((e & f) ^ (~e & g)) + k[i] + w[i]) >>> 0, u = ((r(a, 2) ^ r(a, 13) ^ r(a, 22)) + ((a & b) ^ (a & c) ^ (b & c))) >>> 0; [z,g,f,e,d,c,b,a] = [g,f,e,(d + t) >>> 0,c,b,a,(t + u) >>> 0]; }
        [a,b,c,d,e,f,g,z].forEach((v, i) => { h[i] = (h[i] + v) >>> 0; });
    }
    return h.map(x => x.toString(16).padStart(8, "0")).join("").toUpperCase();
}
export function intentHash(payload, transferId) {
    id(transferId); guid(payload?.requestId);
    if (!payload || !["M", "S"].includes(payload.mode) || !Number.isSafeInteger(payload.expectedRevision) || payload.expectedRevision < 0 || payload.expectedRevision >= 2147483647 || !hex(payload.sourceVersion, 64) || !hex(payload.policyVersion, 16) || !day(payload.warehouseDate) || !Array.isArray(payload.lots) || !payload.lots.length || payload.lots.length > 500) throw new SourceInputError("Intent nguồn thiếu phiên bản, ngày hoặc phân bổ.");
    const seen = new Set();
    const lots = payload.lots.map(x => {
        id(x?.transferDetailId); id(x.lotId); const n = cents(x.quantity); if (!n || !hex(x.expectedBalanceVersion, 16)) throw new SourceInputError("Phân bổ hoặc rowversion không hợp lệ.");
        const pair = `${x.transferDetailId}:${x.lotId}`; if (seen.has(pair)) throw new SourceInputError("Phân bổ cùng dòng/lô bị trùng."); seen.add(pair);
        const fraction = (n % 100n).toString().padStart(2, "0").replace(/0+$/, "");
        return { TransferDetailId: x.transferDetailId, LotId: x.lotId, Quantity: `${n / 100n}${fraction ? "." + fraction : ""}`, Version: x.expectedBalanceVersion.toUpperCase() };
    }).sort((a, b) => a.TransferDetailId - b.TransferDetailId || a.LotId - b.LotId);
    return sha256Ascii(JSON.stringify(["TRANSFER_LOT_DRAFT_V1", payload.mode, transferId, payload.expectedRevision, payload.sourceVersion.toUpperCase(), payload.policyVersion.toUpperCase(), payload.warehouseDate, lots]));
}

export function validatePreview(raw, context) {
    const p = JSON.parse(JSON.stringify(raw));
    if (!p || p.transferId !== id(context.transferId) || p.fromWarehouseId !== id(context.fromWarehouseId) || p.toWarehouseId !== id(context.toWarehouseId) || p.mode !== context.mode || p.mode !== (p.fromWarehouseId === p.toWarehouseId ? "M" : "S") || p.status !== "APPROVED" || !Number.isSafeInteger(p.revision) || p.revision < 0 || p.revision >= 2147483647 || !hex(p.sourceVersion, 64) || !hex(p.policyVersion, 16) || !day(p.warehouseDate) || typeof p.csrfToken !== "string" || !p.csrfToken || typeof p.canPost !== "boolean" || typeof p.expiryDayInclusive !== "boolean" || typeof p.openingCohortFifoAllowed !== "boolean") throw new SourceInputError("Nguồn không khớp phiếu/kho/phiên bản hiện trên trang; tải lại toàn trang.");
    for (const name of ["lines", "locations", "balances", "products", "allocations", "suggestedPicks"]) if (!Array.isArray(p[name])) throw new SourceInputError("Ảnh chụp nguồn không đầy đủ.");
    if (!p.lines.length || p.lines.length > 50 || typeof p.requiresSourceReallocation !== "boolean") throw new SourceInputError("Phạm vi nguồn không hợp lệ.");
    const locations = new Map(), lines = new Map(), balances = new Map(), products = new Set(), lots = new Map();
    for (const x of p.locations) { id(x.locationId); id(x.warehouseId); if (locations.has(x.locationId) || typeof x.isActive !== "boolean" || typeof x.isQuarantine !== "boolean" || ![p.fromWarehouseId, p.toWarehouseId].includes(x.warehouseId)) throw new SourceInputError("Danh sách ô nguồn/đích mâu thuẫn."); locations.set(x.locationId, x); }
    for (const x of p.lines) {
        id(x.transferDetailId); id(x.productId); id(x.fromLocationId); id(x.toLocationId);
        const from = locations.get(x.fromLocationId), to = locations.get(x.toLocationId);
        if (lines.has(x.transferDetailId) || typeof x.isTracked !== "boolean" || !cents(x.quantity) || !from?.isActive || !to?.isActive || from.warehouseId !== p.fromWarehouseId || to.warehouseId !== p.toWarehouseId || x.fromLocationId === x.toLocationId || (p.mode === "S" ? from.isQuarantine || to.isQuarantine : from.isQuarantine && !to.isQuarantine)) throw new SourceInputError("Dòng native hoặc ô cách ly không hợp lệ.");
        lines.set(x.transferDetailId, x);
    }
    if (!p.lines.some(x => x.isTracked)) throw new SourceInputError("Nguồn không có SKU theo lô; cần giữ luồng native.");
    for (const x of p.products) { id(x.productId); if (products.has(x.productId) || typeof x.expiryRequired !== "boolean" || !p.lines.some(n => n.isTracked && n.productId === x.productId)) throw new SourceInputError("Chính sách SKU nguồn bị trùng hoặc thiếu."); cents(x.protectedHeld, null, false, true); products.add(x.productId); }
    for (const x of p.lines.filter(n => n.isTracked)) if (!products.has(x.productId)) throw new SourceInputError("Thiếu chính sách/giữ hàng của SKU.");
    for (const x of p.balances) {
        id(x.productId); id(x.locationId); id(x.lotId); const location = locations.get(x.locationId), k = key(x.locationId, x.productId, x.lotId);
        if (balances.has(k) || !products.has(x.productId) || location?.warehouseId !== p.fromWarehouseId || !hex(x.balanceVersion, 16) || typeof x.lotCode !== "string" || !x.lotCode || typeof x.isVerified !== "boolean" || typeof x.isActive !== "boolean" || typeof x.isOpeningCohort !== "boolean" || (x.manufactureDate !== null && !day(x.manufactureDate)) || (x.expiryDate !== null && !day(x.expiryDate)) || (x.manufactureDate && x.expiryDate && x.manufactureDate > x.expiryDate) || (x.receivedAt !== null && (typeof x.receivedAt !== "string" || Number.isNaN(Date.parse(x.receivedAt))))) throw new SourceInputError("Metadata/số dư lô nguồn không đầy đủ.");
        cents(x.quantity); const identity = JSON.stringify([x.productId, x.lotCode, x.manufactureDate, x.expiryDate, x.isVerified]); if (lots.has(x.lotId) && lots.get(x.lotId) !== identity) throw new SourceInputError("Cùng LotId có metadata mâu thuẫn."); lots.set(x.lotId, identity); balances.set(k, x);
    }
    if (p.mode === "M" && (p.requiresSourceReallocation || p.allocations.length || p.suggestedPicks.length)) throw new SourceInputError("Nguồn chuyển nội bộ có kế hoạch xuất không phù hợp.");
    if (p.mode === "S" && !p.requiresSourceReallocation) validateAllocations(p, p.allocations);
    for (const x of p.suggestedPicks) { id(x.productId); id(x.lotId); id(x.locationId); if (x.warehouseId !== p.fromWarehouseId || !cents(x.quantity) || !balances.has(key(x.locationId, x.productId, x.lotId))) throw new SourceInputError("Gợi ý đổi ô không thuộc nguồn đã nạp."); }
    if (p.mode === "S" && p.requiresSourceReallocation && !p.suggestedPicks.length) throw new SourceInputError("Thiếu gợi ý nguồn để đối soát.");
    return p;
}
function validateAllocations(p, rows) {
    if (!rows.length || rows.length > 500) throw new SourceInputError("Cần 1–500 phân bổ lô.");
    const lines = new Map(p.lines.map(x => [x.transferDetailId, x])), balances = new Map(p.balances.map(x => [key(x.locationId, x.productId, x.lotId), x])), totals = new Map(), gross = new Map(), incoming = new Map(), seen = new Set();
    for (const x of rows) {
        const n = lines.get(id(x.transferDetailId)); id(x.lotId); const field = `amount-${x.transferDetailId}-${x.lotId}`, pair = `${x.transferDetailId}:${x.lotId}`, quantity = cents(x.quantity, field);
        if (!n?.isTracked || !quantity || seen.has(pair)) throw new SourceInputError("Phân bổ phải thuộc đúng dòng theo lô và không trùng.", field); seen.add(pair);
        const k = key(n.fromLocationId, n.productId, x.lotId), b = balances.get(k);
        if (!b?.isActive || !hex(x.expectedBalanceVersion, 16) || x.expectedBalanceVersion.toUpperCase() !== b.balanceVersion.toUpperCase()) throw new SourceInputError("Lô hoặc phiên bản không thuộc ô nguồn hiện tại.", field);
        if (p.mode === "S" && (!b.isVerified || b.lotCode === "__UNVERIFIED__" || !b.receivedAt)) throw new SourceInputError("Đề nghị xuất chứa lô chưa xác minh hoặc thiếu tuổi nguồn.", field);
        const used = (gross.get(k) || 0n) + quantity; if (used > cents(b.quantity)) throw new SourceInputError("Tổng xuất lô vượt tồn ban đầu; hàng chuyển vào không tài trợ ô nguồn.", field); gross.set(k, used);
        totals.set(n.transferDetailId, (totals.get(n.transferDetailId) || 0n) + quantity);
        if (p.mode === "M") { const target = key(n.toLocationId, n.productId, x.lotId); incoming.set(target, (incoming.get(target) || 0n) + quantity); }
    }
    for (const n of p.lines.filter(x => x.isTracked)) if (totals.get(n.transferDetailId) !== cents(n.quantity)) throw new SourceInputError("Tổng lô phải khớp riêng từng dòng native.", `line-${n.transferDetailId}`);
    if (p.mode === "M") {
        const cells = new Map(); for (const b of p.balances) { const k = `${b.locationId}:${b.productId}`; cells.set(k, (cells.get(k) || 0n) + cents(b.quantity)); }
        for (const k of new Set([...gross.keys(), ...incoming.keys()])) { const after = cents(balances.get(k)?.quantity ?? "0") - (gross.get(k) || 0n) + (incoming.get(k) || 0n); if (after < 0n || after > MAX) throw new SourceInputError("Tồn lô đích sau chuyển vượt sức chứa."); const [location, product] = k.split(":"); const cell = `${location}:${product}`; cells.set(cell, (cells.get(cell) || 0n) - (gross.get(k) || 0n) + (incoming.get(k) || 0n)); }
        for (const after of cells.values()) if (after < 0n || after > MAX) throw new SourceInputError("Tổng tồn ô sau chuyển vượt miền native.");
    }
}
export function buildIntent(p, transferId, requestId, inputs = []) {
    if (p.requiresSourceReallocation) throw new SourceInputError("Cần sửa ô native theo gợi ý rồi tải lại toàn trang; chưa thể lưu nháp.");
    let lots;
    if (p.mode === "S") lots = p.allocations.map(x => ({ transferDetailId: x.transferDetailId, lotId: x.lotId, quantity: amount(cents(x.quantity)), expectedBalanceVersion: x.expectedBalanceVersion }));
    else {
        const lines = new Map(p.lines.map(x => [x.transferDetailId, x]));
        lots = inputs.flatMap(x => { const n = cents(x.value, x.field, true); if (!n) return []; const line = lines.get(x.transferDetailId), b = p.balances.find(y => y.productId === line?.productId && y.locationId === line?.fromLocationId && y.lotId === x.lotId); if (!b) throw new SourceInputError("Lô nhập không thuộc dòng nguồn.", x.field); return [{ transferDetailId: x.transferDetailId, lotId: x.lotId, quantity: amount(n), expectedBalanceVersion: b.balanceVersion }]; });
    }
    validateAllocations(p, lots);
    const payload = { requestId: guid(requestId), mode: p.mode, expectedRevision: p.revision, sourceVersion: p.sourceVersion, policyVersion: p.policyVersion, warehouseDate: p.warehouseDate, lots };
    intentHash(payload, transferId); return payload;
}
export function validateStatus(data, requestId, transferId, mode) {
    if (!data || guid(data.requestId) !== guid(requestId) || data.transferId !== id(transferId) || data.mode !== mode) throw new SourceInputError("Trạng thái không thuộc đúng mã, phiếu và mode nguồn.");
    if (data.state === "missing") { if (data.revision !== null || data.postingId !== null || data.intentHash !== null) throw new SourceInputError("Missing có dữ liệu mâu thuẫn."); }
    else if (data.state === "saved" || data.state === "posted") { id(data.revision); if (!hex(data.intentHash, 64) || (data.state === "saved" ? data.postingId !== null : !posting(data.postingId))) throw new SourceInputError("Trạng thái thiếu dấu đối chiếu intent hoặc bút toán."); }
    else throw new SourceInputError("Trạng thái chưa xác định; dừng gửi lại.");
    return data;
}
export class SourceFlow {
    constructor(transferId, mode, canPost) { this.transferId = id(transferId); if (!["M", "S"].includes(mode)) throw new SourceInputError("Mode nguồn không hợp lệ."); this.mode = mode; this.canPost = canPost === true; this.phase = "editing"; this.body = null; this.hash = null; this.saveConfirmed = false; this.result = null; this.blocked = false; }
    get requestId() { return this.body ? JSON.parse(this.body).requestId : null; }
    stop(message = "Chỉ đối soát yêu cầu hiện tại; không ghi tiếp.") { this.blocked = true; this.phase = "readonly"; throw new SourceInputError(message); }
    prepare(payload) { if (this.phase !== "editing" || this.blocked || payload.mode !== this.mode) throw new SourceInputError("Yêu cầu nguồn hiện tại đã khóa."); this.hash = intentHash(payload, this.transferId); this.body = JSON.stringify(payload); this.phase = "prepared"; }
    beginSave() { if (this.blocked || !["prepared", "retry-save"].includes(this.phase)) throw new SourceInputError("Chỉ thử lưu lại sau khi đọc missing cho đúng mã đang giữ."); this.phase = "saving"; return this.body; }
    saved(data) {
        if (this.phase !== "saving" || !data || guid(data.requestId) !== this.requestId || data.transferId !== this.transferId || data.mode !== this.mode || data.revision !== JSON.parse(this.body).expectedRevision + 1 || typeof data.alreadySaved !== "boolean" || !hex(data.intentHash, 64) || data.intentHash.toUpperCase() !== this.hash) return this.stop("Biên nhận lưu không khớp nội dung đang hiển thị.");
        this.saveConfirmed = true; this.phase = this.canPost ? "unconfirmed" : "draft-recorded";
    }
    beginPost() { if (!this.canPost || this.blocked || this.phase !== "saved") throw new SourceInputError("Cần đủ quyền và đọc saved với đúng dấu intent trước khi ghi sổ."); this.phase = "posting"; return JSON.stringify({ requestId: this.requestId }); }
    posted(data) { if (this.phase !== "posting" || !data || guid(data.requestId) !== this.requestId || data.transferId !== this.transferId || data.mode !== this.mode || typeof data.alreadyPosted !== "boolean") return this.stop("Kết quả ghi sổ không khớp yêu cầu gốc."); posting(data.postingId); this.result = data; this.phase = "posted"; }
    uncertain() { if (this.body && !this.blocked && this.phase !== "posted") this.phase = "unconfirmed"; }
    rejected() { if (this.body) { this.blocked = true; this.phase = "readonly"; } }
    observe(data) {
        const target = this.requestId || data?.requestId;
        try { validateStatus(data, target, this.transferId, this.mode); }
        catch (e) { if (this.body) return this.stop(e.message); this.blocked = true; this.phase = "readonly"; throw e; }
        if (!this.body) { this.blocked = true; this.phase = "readonly"; return this.phase; }
        if (data.state === "missing") { if (this.saveConfirmed || this.result) return this.stop("Missing mâu thuẫn với biên nhận đã lưu/ghi; dừng đối soát."); if (!this.blocked) this.phase = "retry-save"; }
        else {
            if (data.revision !== JSON.parse(this.body).expectedRevision + 1 || data.intentHash.toUpperCase() !== this.hash) return this.stop("Nháp trên server khác nội dung đã khóa trên trang này.");
            if (data.state === "saved") { if (this.result) return this.stop("Saved mâu thuẫn với bút toán đã ghi."); this.saveConfirmed = true; if (!this.blocked) this.phase = this.canPost ? "saved" : "draft-recorded"; }
            else { if (this.result && this.result.postingId !== data.postingId) return this.stop("Bút toán đọc lại khác biên nhận trước."); this.saveConfirmed = true; this.result = data; this.phase = "posted"; }
        }
        return this.phase;
    }
}

function mountSource(root) {
    const find = selector => root.querySelector(selector), labels = new Map(JSON.parse(find("[data-source-labels]").textContent).map(x => [x.id, x]));
    const context = { transferId: Number(root.dataset.transferId), fromWarehouseId: Number(root.dataset.fromWarehouse), toWarehouseId: Number(root.dataset.toWarehouse), mode: root.dataset.mode };
    const flow = new SourceFlow(context.transferId, context.mode, root.dataset.canPost === "true"), api = root.dataset.api;
    const load = find("[data-source-load]"), save = find("[data-source-save]"), post = find("[data-source-post]"), check = find("[data-source-check]"), recovery = find("[data-source-recovery]"), editor = find("[data-source-editor]"), error = find("[data-source-error]"), status = find("[data-source-status]"), rows = find("[data-source-rows]");
    let preview = null, busy = false, inputRows = [];
    const node = (tag, text, className = "") => { const x = document.createElement(tag); x.textContent = text; if (className) x.className = className; return x; };
    function clearError() { error.replaceChildren(); error.hidden = true; for (const x of root.querySelectorAll('[aria-invalid="true"]')) { x.removeAttribute("aria-invalid"); x.setAttribute("aria-describedby", "lot-source-amount-help"); } for (const x of root.querySelectorAll(".source-inline-error")) x.remove(); }
    function showError(problem) {
        clearError(); error.hidden = false; error.append(node("h2", "Chưa thể tiếp tục", "h5"));
        const field = problem.field && root.querySelector(`#lot-source-${problem.field}`);
        if (field) { field.setAttribute("aria-invalid", "true"); const inline = node("p", problem.message, "source-inline-error"); inline.id = field.id + "-error"; field.setAttribute("aria-describedby", `lot-source-amount-help ${inline.id}`); field.after(inline); const link = node("a", problem.message); link.href = "#" + field.id; link.addEventListener("click", e => { e.preventDefault(); field.focus({ preventScroll: true }); field.scrollIntoView({ block: "center" }); }); error.append(link); }
        else error.append(node("p", problem.message || "Chưa đọc được kết quả chắc chắn; đối soát đúng mã yêu cầu."));
        error.focus({ preventScroll: true }); error.scrollIntoView({ block: "center" });
    }
    function sync() {
        load.disabled = busy || !!flow.body || flow.blocked;
        save.disabled = busy || flow.blocked || !preview || preview.requiresSourceReallocation || !["editing", "retry-save"].includes(flow.phase);
        save.textContent = flow.phase === "retry-save" ? "Thử lưu lại đúng mã và nội dung cũ" : "Lưu nháp phân bổ nguồn";
        post.disabled = busy || !flow.canPost || flow.blocked || flow.phase !== "saved"; post.hidden = !flow.canPost;
        check.disabled = busy || !flow.canPost; recovery.readOnly = !!flow.body;
        for (const x of inputRows) x.input.disabled = busy || !!flow.body || x.unavailable;
        root.setAttribute("aria-busy", String(busy));
    }
    async function request(suffix, body = null) {
        const controller = new AbortController(), timeout = setTimeout(() => controller.abort(), 30000);
        try {
            const response = await fetch(api + suffix, { method: body === null ? "GET" : "POST", credentials: "same-origin", cache: "no-store", redirect: "error", signal: controller.signal,
                headers: body === null ? {} : { "Content-Type": "application/json", "RequestVerificationToken": preview.csrfToken }, ...(body === null ? {} : { body }) });
            let data; try { data = await response.json(); } catch { throw new SourceInputError("Phản hồi không đọc được; giữ nguyên mã để đối soát."); }
            if (!response.ok) { if (flow.body && response.status >= 400 && response.status < 500) flow.rejected(); const failure = new SourceInputError(data.detail || "Yêu cầu bị từ chối; đối soát trước khi thao tác tiếp."); failure.httpStatus = response.status; throw failure; }
            return data;
        } finally { clearTimeout(timeout); }
    }
    async function run(action, writing = false) { if (busy) return; busy = true; clearError(); sync(); try { await action(); } catch (e) { if (writing) flow.uncertain(); showError(e); if (flow.body && flow.phase !== "posted") status.textContent = "Chưa xác nhận được kết quả; giữ mã và nội dung gốc, đọc trạng thái trước khi gửi tiếp."; } finally { busy = false; sync(); } }
    function render(p) {
        rows.replaceChildren(); inputRows = [];
        find("[data-source-clock]").textContent = `Ngày địa phương kho nguồn: ${p.warehouseDate}. Nháp ${p.revision}. Mode ${p.mode}. Đơn vị cơ sở.`;
        find("[data-source-authority]").textContent = flow.canPost ? "Bạn có quyền chốt; adapter vẫn kiểm lại quyền/phạm vi trong transaction." : "Bạn chỉ lập nháp. Không có quyền ghi sổ/tra cứu nguồn; nếu mất phản hồi, giữ GUID và nhờ đối soát.";
        for (const product of p.products) rows.append(node("p", `SKU ${product.productId}: đang giữ ${display(product.protectedHeld, true)} đơn vị đủ điều kiện. Server kiểm lại giữ hàng/ngày kho khi chốt.`, "text-muted"));
        for (const line of p.lines) {
            const label = labels.get(line.transferDetailId), section = node("section", "", "source-line"), heading = node("h2", label.product, "h5"); heading.id = `lot-source-line-${line.transferDetailId}`; heading.tabIndex = -1; section.append(heading, node("p", `${label.from} → ${label.to} · Lượng native: ${display(line.quantity)}${line.isTracked ? "" : " · Không theo lô, giữ nguyên dòng native."}`));
            if (line.isTracked) for (const b of p.balances.filter(x => x.productId === line.productId && x.locationId === line.fromLocationId)) {
                const box = node("fieldset", "", "border rounded p-3 mb-2"); box.append(node("legend", `Lô ${b.lotCode}`, "h6"), node("p", `Tồn ban đầu: ${display(b.quantity)} · Hạn: ${b.expiryDate || "Không có"} · ${b.isVerified ? "Đã xác minh" : "Chưa xác minh"}`, "text-muted"));
                if (p.mode === "M") {
                    const field = `amount-${line.transferDetailId}-${b.lotId}`, input = document.createElement("input"), labelNode = node("label", `Lượng chuyển lô ${b.lotCode}`, "form-label");
                    input.id = "lot-source-" + field; labelNode.htmlFor = input.id; input.className = "form-control source-quantity"; input.type = "text"; input.inputMode = "numeric"; input.dataset.wholeNumber = ""; input.pattern = "[0-9]+"; input.value = "0"; input.maxLength = 16; input.autocomplete = "off"; input.setAttribute("aria-describedby", "lot-source-amount-help");
                    const unavailable = !b.isActive || cents(b.quantity) === 0n; input.disabled = unavailable; box.append(labelNode, input); inputRows.push({ transferDetailId: line.transferDetailId, lotId: b.lotId, field, input, unavailable });
                } else { const allocated = p.allocations.filter(x => x.transferDetailId === line.transferDetailId && x.lotId === b.lotId); for (const a of allocated) box.append(node("p", `Đề nghị FEFO/FIFO: ${display(a.quantity)}`, "fw-semibold")); }
                section.append(box);
            }
            rows.append(section);
        }
        if (p.requiresSourceReallocation) { rows.append(node("p", "Đề nghị FEFO/FIFO cần đổi ô native. Sửa phiếu qua quy trình hiện có hoặc nhờ người có quyền, rồi tải lại toàn trang. Chưa thể lưu/ghi sổ.", "text-danger")); for (const x of p.suggestedPicks) rows.append(node("p", `Gợi ý: SKU ${x.productId}, lô ${x.lotId}, ô ${x.locationId}: ${display(x.quantity)}`)); }
    }
    function lockedSummary() {
        const payload = JSON.parse(flow.body), list = find("[data-source-summary]"); list.replaceChildren();
        for (const x of payload.lots) { const line = preview.lines.find(y => y.transferDetailId === x.transferDetailId), b = preview.balances.find(y => y.productId === line.productId && y.locationId === line.fromLocationId && y.lotId === x.lotId); list.append(node("li", `${labels.get(x.transferDetailId).product} · ${b.lotCode}: ${display(x.quantity)}`)); }
        for (const line of preview.lines.filter(x => !x.isTracked)) list.append(node("li", `${labels.get(line.transferDetailId).product} · native không theo lô: ${display(line.quantity)}`));
        find("[data-source-request]").textContent = flow.requestId; find("[data-source-hash]").textContent = flow.hash; recovery.value = flow.requestId; find("[data-source-intent]").hidden = false;
    }
    async function readStatus() {
        const target = guid(recovery.value); if (flow.requestId && target !== flow.requestId) throw new SourceInputError("Chỉ đọc đúng mã đang giữ trên trang này.", "recovery");
        const data = await request("/Requests/" + target); validateStatus(data, target, context.transferId, context.mode); flow.observe(data);
        status.textContent = data.state === "posted" ? `Đã đối chiếu bút toán nguồn ${data.postingId}. Không ghi lần hai.` : data.state === "saved" ? (flow.blocked ? "Đã thấy nháp; trang chỉ đối soát vì không có nội dung gốc hợp lệ để ghi tiếp." : "Đã đọc đúng nháp và dấu intent. Đối chiếu nội dung rồi xác nhận ghi sổ.") : "Chưa thấy mã ở thời điểm đọc. Chỉ thử lưu cùng mã/nội dung đang giữ; không tạo GUID thay thế.";
    }
    load.addEventListener("click", () => run(async () => {
        if (flow.body || flow.blocked) throw new SourceInputError("Không thay nguồn khi đang giữ yêu cầu chưa đối soát.");
        preview = null; inputRows = []; rows.replaceChildren(); editor.hidden = true; status.textContent = "Đang tải ảnh chụp nguồn đầy đủ; chưa gửi thay đổi.";
        const p = validatePreview(await request(""), context);
        if (p.lines.length !== labels.size || p.lines.some(x => !labels.has(x.transferDetailId) || cents(labels.get(x.transferDetailId).quantity) !== cents(x.quantity))) throw new SourceInputError("Dòng native trên trang đã cũ; tải lại toàn trang trước khi phân bổ.");
        flow.canPost = flow.canPost && p.canPost; preview = p; render(p); editor.hidden = false;
        const native = document.querySelector("[data-native-transfer-source]"); if (native) native.hidden = true;
        status.textContent = p.requiresSourceReallocation ? "Cần sửa phân bố ô native; chưa gửi thay đổi nào." : "Đã tải nguồn. Nhập/đối chiếu phân bổ; chưa lưu hoặc ghi sổ.";
    }));
    save.addEventListener("click", () => run(async () => {
        if (flow.phase === "editing") {
            for (const row of inputRows) if (!/^\d+$/.test(row.input.value.trim())) throw new SourceInputError("Nhập số nguyên không âm, không dùng dấu thập phân.", row.field);
            const payload = buildIntent(preview, context.transferId, newGuid(), inputRows.map(x => ({ ...x, value: x.input.value }))); flow.prepare(payload); lockedSummary();
        }
        const body = flow.beginSave(); const data = await request("/Draft", body); flow.saved(data);
        status.textContent = "Đã nhận biên nhận lưu nháp; chưa ghi sổ."; if (flow.canPost) await readStatus();
    }, true));
    post.addEventListener("click", () => run(async () => { const body = flow.beginPost(); const result = await request("/Post", body); flow.posted(result); status.textContent = `Đã ghi sổ nguồn ${result.postingId}. ${context.mode === "S" ? "Hàng đang trên đường; kho đích nhận riêng." : "Đã chuyển vị trí."}`; }, true));
    check.addEventListener("click", () => run(readStatus));
    root.addEventListener("keydown", e => { if (e.key === "Enter" && e.target.tagName === "INPUT") e.preventDefault(); });
    sync();
}
if (typeof document !== "undefined") for (const root of document.querySelectorAll("[data-lot-source]")) mountSource(root);
