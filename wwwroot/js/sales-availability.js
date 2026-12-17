(() => {
    const table = document.querySelector("[data-availability-url]");
    const warehouse = document.querySelector("[data-order-warehouse]");
    if (!table?.dataset.availabilityUrl || !warehouse) return;

    let pending = new AbortController();
    const number = new Intl.NumberFormat("vi-VN", { maximumFractionDigits: 2 });
    async function refresh() {
        pending.abort();
        pending = new AbortController();
        const signal = pending.signal;
        const lookups = new Map();
        const mode = document.querySelector("[data-availability-mode]");
        mode.textContent = "";
        for (const row of table.tBodies[0].rows) {
            const productId = row.querySelector('select[name$=".ProductId"]').value;
            const output = row.querySelector("[data-availability]");
            if (!warehouse.value || !productId) {
                output.textContent = "—";
                continue;
            }
            output.textContent = "Đang tra…";
            if (!lookups.has(productId)) {
                const url = new URL(table.dataset.availabilityUrl, window.location.origin);
                url.search = new URLSearchParams({ warehouseId: warehouse.value, productId }).toString();
                lookups.set(productId, fetch(url, { signal }).then(response => {
                    if (!response.ok) throw new Error("Availability request failed");
                    return response.json();
                }));
            }
            lookups.get(productId).then(result => {
                if (signal.aborted) return;
                const base = row.querySelector('select[name$=".ProductId"]')?.selectedOptions[0]?.dataset.unit;
                output.textContent = number.format(result.quantity) + (base ? " " + base : "");
                mode.textContent = result.reservedOnApproval ? "Đơn được giữ hàng khi quản lý duyệt." : "Kho chưa bật giữ hàng khi duyệt.";
            }).catch(() => {
                if (!signal.aborted) output.textContent = "Chưa tra được";
            });
        }
    }

    warehouse.addEventListener("change", refresh);
    table.addEventListener("change", event => {
        if (event.target.matches('select[name$=".ProductId"]')) refresh();
    });
    new MutationObserver(refresh).observe(table.tBodies[0], { childList: true });
    refresh();
})();

