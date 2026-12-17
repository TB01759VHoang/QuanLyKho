(() => {
    const form = document.querySelector('[data-lot-receipt]');
    if (!form) return;
    const renumber = () => form.querySelectorAll('[data-lot-row]').forEach((row, index) => {
        row.querySelectorAll('input[name]').forEach(input => {
            input.name = input.name.replace(/Lines\[\d+\]/, `Lines[${index}]`);
            if (input.id) {
                const label = row.querySelector(`label[for="${input.id}"]`);
                input.id = input.id.replace(/-\d+$/, `-${index}`);
                if (label) label.htmlFor = input.id;
            }
        });
    });
    form.addEventListener('click', event => {
        const add = event.target.closest('[data-lot-add]');
        if (add) {
            if (form.querySelectorAll('[data-lot-row]').length >= 500) return;
            const body = add.closest('[data-lot-group]').querySelector('tbody');
            const copy = body.firstElementChild.cloneNode(true);
            copy.querySelectorAll('input:not([type="hidden"])').forEach(input => input.value = input.type === 'number' ? '0' : '');
            body.append(copy); renumber(); copy.querySelector('input:not([type="hidden"])').focus();
        }
        const remove = event.target.closest('[data-lot-remove]');
        if (remove && remove.closest('tbody').children.length > 1) { remove.closest('tr').remove(); renumber(); }
    });
})();
