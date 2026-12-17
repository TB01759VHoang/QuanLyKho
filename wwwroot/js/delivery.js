(() => {
    const form = document.querySelector('.trip-form');
    const method = form.querySelector('#Method');
    const all = form.querySelector('[data-all]');
    const inputs = [...form.querySelectorAll('[data-qty]')];
    function showFields() {
        const pickup = method.value === 'PICKUP', carrier = method.value === 'CARRIER';
        form.querySelector('[data-address]').hidden = pickup;
        form.querySelector('[data-pickup]').hidden = !pickup;
        form.querySelector('[data-carrier]').hidden = !carrier;
        form.querySelector('#Address').required = !pickup;
        form.querySelector('#Carrier').required = carrier;
        form.querySelector('[data-next]').textContent = pickup
            ? 'Xác nhận khách nhận hàng tại kho sau khi lập đợt.'
            : carrier ? 'Bàn giao cho đơn vị vận chuyển trên phiếu xuất.'
                      : 'Phân tài xế và số kiện trên phiếu xuất sau khi xác nhận.';
    }
    function refresh() {
        let selected = 0, remaining = 0, invalid = 0;
        const exhausted = inputs.every(i => Number(i.max) === 0);
        all.disabled = exhausted;
        form.querySelector('[value="confirm"]').disabled = exhausted;
        for (const field of inputs) {
            const qty = field.valueAsNumber, max = Number(field.max);
            const message = qty > max ? 'Tối đa ' + max + '.' :
                !/^\d+$/.test(field.value) || !Number.isInteger(qty) || qty < 0 ? 'Nhập số nguyên từ 0.' : '';
            field.setCustomValidity(message);
            field.setAttribute('aria-invalid', String(!!message));
            document.getElementById(field.getAttribute('aria-describedby')).textContent = message;
            if (message) invalid++;
            if (qty > 0) selected++;
            if (qty < max) remaining++;
        }
        all.checked = !exhausted && inputs.every(i => i.valueAsNumber === Number(i.max));
        all.indeterminate = selected > 0 && !all.checked;
        form.querySelector('[data-summary]').textContent =
            exhausted ? 'Phiếu đã được phân hết. Quay lại phiếu xuất để kiểm tra các đợt khác.' :
            invalid ? 'Kiểm tra lại số lượng ở ' + invalid + ' dòng.' :
            selected ? 'Đã chọn ' + selected + ' dòng hàng.' + (remaining ? ' Còn ' + remaining + ' dòng có thể phân tiếp.' : '')
                     : 'Nhập số giao cho ít nhất một dòng để xác nhận.';
    }
    all.addEventListener('change', () => {
        for (const field of inputs) field.value = all.checked ? field.max : '0';
        refresh();
    });
    inputs.forEach(field => {
        field.addEventListener('input',refresh);
        field.addEventListener('change',refresh);
    });
    method.addEventListener('change',showFields);
    showFields();
    refresh();
})();
