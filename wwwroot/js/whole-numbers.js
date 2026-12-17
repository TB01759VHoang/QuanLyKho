(() => {
    const selector = 'input[data-whole-number], input[type="number"]';
    const message = 'Nhập số nguyên không âm, không dùng dấu thập phân hoặc dấu phân cách hàng nghìn.';
    function validate(input) {
        const raw = input.value.trim();
        input.setCustomValidity(raw && !/^\d+$/.test(raw) ? message : '');
    }
    function normalize(input) {
        if (/^\d+\.0+$/.test(input.value)) input.value = input.value.split('.')[0];
        validate(input);
    }
    function refresh(form) { form?.querySelectorAll(selector).forEach(validate); }
    document.querySelectorAll(selector).forEach(normalize);
    document.addEventListener('input', event => {
        if (event.target.form) refresh(event.target.form);
        else if (event.target.matches(selector)) validate(event.target);
    });
    document.addEventListener('change', event => {
        if (event.target.matches(selector) && /^\d+\.0+$/.test(event.target.value))
            event.target.value = event.target.value.split('.')[0];
        if (event.target.form) refresh(event.target.form);
        else if (event.target.matches(selector)) validate(event.target);
    });
    document.addEventListener('click', event =>
        event.target.closest?.('button, input[type="submit"]')?.form?.querySelectorAll(selector).forEach(normalize));
    document.addEventListener('reset', event => queueMicrotask(() => refresh(event.target)));
    document.addEventListener('submit', event => {
        if(event.submitter?.formNoValidate)return;
        event.target.querySelectorAll(selector).forEach(validate);
        if (!event.target.checkValidity()) { event.preventDefault(); event.target.reportValidity(); }
    }, true);
})();
