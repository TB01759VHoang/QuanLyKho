(() => {
    const trigger = document.querySelector("[data-customer-create]");
    const dialog = document.querySelector("#new-sales-customer");
    const warehouse = document.querySelector("[data-order-warehouse]");
    const customer = document.querySelector("[data-order-partner]");
    if (!trigger || !dialog || !warehouse || !customer) return;

    const modal = bootstrap.Modal.getOrCreateInstance(dialog);
    const form = dialog.querySelector("form");
    const nameInput = dialog.querySelector("#new-customer-name");
    const feedback = dialog.querySelector("[data-customer-errors]");
    const submit = form.querySelector('button[type="submit"]');
    const status = document.querySelector("[data-customer-status]");
    let isSaving = false;
    let created = false;

    trigger.addEventListener("click", () => {
        if (!warehouse.reportValidity()) return;
        feedback.hidden = true;
        status.textContent = "";
        created = false;
        modal.show();
    });

    dialog.addEventListener("shown.bs.modal", () => nameInput.focus());
    dialog.addEventListener("hide.bs.modal", event => {
        if (isSaving) event.preventDefault();
    });
    dialog.addEventListener("hidden.bs.modal", () => (created ? customer : trigger).focus());

    form.addEventListener("submit", async event => {
        event.preventDefault();
        if (isSaving) return;
        if (!nameInput.value.trim()) {
            feedback.textContent = "Nhập tên khách hàng.";
            feedback.hidden = false;
            nameInput.focus();
            return;
        }
        isSaving = true;
        submit.disabled = true;
        submit.textContent = "Đang lưu…";
        feedback.hidden = true;
        try {
            const fields = new FormData(form);
            fields.set("WarehouseId", warehouse.value);
            const response = await fetch(form.action, { method: "POST", body: fields });
            const payload = response.headers.get("content-type")?.includes("json") ? await response.json() : null;
            if (!response.ok || !payload?.id) {
                const detail = payload?.errors && Object.values(payload.errors).flat()[0];
                throw new Error(detail || payload?.message || "Chưa lưu được khách hàng. Kiểm tra quyền và thử lại.");
            }
            customer.add(new Option(payload.code + " · " + payload.name, String(payload.id), false, true));
            customer.dispatchEvent(new Event("change", { bubbles: true }));
            status.textContent = "Đã thêm và chọn " + payload.name + " (" + payload.code + ").";
            form.reset();
            created = true;
        } catch (error) {
            feedback.textContent = error instanceof TypeError ? "Mất kết nối. Kiểm tra danh sách khách hàng trước khi lưu lại." : error.message;
            feedback.hidden = false;
        } finally {
            isSaving = false;
            submit.disabled = false;
            submit.textContent = "Lưu khách hàng";
        }
        if (created) modal.hide();
    });
})();

