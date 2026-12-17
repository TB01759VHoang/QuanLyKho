(() => {
    const phone = window.matchMedia('(max-width: 991.98px)');
    if (!phone.matches && window.matchMedia('(hover: hover) and (pointer: fine)').matches && !document.querySelector('.validation-summary-errors'))
        document.querySelector('[data-desktop-autofocus]')?.focus();

    function prepare(table) {
        const headings = table.tHead?.rows;
        if (!headings || headings.length !== 1 || table.tHead.querySelector('input,select,button')) return;
        const headers = [...headings[0].cells];
        if (headers.some(cell => cell.colSpan !== 1 || cell.rowSpan !== 1)) return;
        const rows = [...table.tBodies].flatMap(body => [...body.rows]);
        if (rows.some(row => row.cells.length !== headers.length && !(row.cells.length === 1 && row.cells[0].colSpan === headers.length))) return;
        const editable = Boolean(table.querySelector('tbody input:not([type="hidden"]),tbody select,tbody textarea'));
        if (!editable && headers.length < 4) return;
        table.classList.add('mobile-card-table');
        table.dataset.mobileKind = editable ? 'form' : 'read';
        // Keep table semantics when mobile CSS changes the visual row layout.
        table.setAttribute('role', 'table');
        table.tHead.setAttribute('role', 'rowgroup');
        headings[0].setAttribute('role', 'row');
        headers.forEach(header => header.setAttribute('role', 'columnheader'));
        for (const body of table.tBodies) body.setAttribute('role', 'rowgroup');
        for (const row of rows) {
            row.setAttribute('role', 'row');
            for (const [index, cell] of [...row.cells].entries()) {
                cell.setAttribute('role', cell.tagName === 'TH' ? 'rowheader' : 'cell');
                if (cell.colSpan > 1) { cell.dataset.mobileEmpty = ''; continue; }
                const actions = index === headers.length - 1 && Boolean(cell.querySelector('button,a.detail-link,a.btn,.row-actions'));
                cell.dataset.mobileLabel = headers[index].textContent.trim() || (actions ? 'Thao tác' : 'Thông tin');
                if (actions) cell.dataset.mobileActions = '';
            }
        }
    }

    function update() {
        document.querySelectorAll('main table.table').forEach(prepare);
        document.querySelectorAll('main .table-responsive').forEach(region => {
            const overflow = region.scrollWidth > region.clientWidth + 1;
            const verticalOverflow = region.scrollHeight > region.clientHeight + 1;
            const scrollLabel = 'Bảng dữ liệu, dùng phím mũi tên để cuộn';
            if (overflow || verticalOverflow) {
                region.tabIndex = 0;
                if (!region.hasAttribute('aria-label')) region.setAttribute('aria-label', scrollLabel);
            } else if ([scrollLabel, 'Bảng dữ liệu, cuộn ngang để xem thêm'].includes(region.getAttribute('aria-label'))) {
                region.removeAttribute('tabindex');
                region.removeAttribute('aria-label');
            }
            let hint = region.nextElementSibling?.matches('[data-mobile-scroll-hint]') ? region.nextElementSibling : null;
            if (overflow && !hint) {
                hint = document.createElement('p');
                hint.dataset.mobileScrollHint = '';
                hint.className = 'mobile-scroll-hint';
                hint.textContent = 'Vuốt ngang để xem các cột còn lại.';
                region.after(hint);
            }
            if (hint) hint.hidden = !phone.matches || !overflow;
        });
    }

    let scheduled = false;
    function schedule() {
        if (scheduled) return;
        scheduled = true;
        requestAnimationFrame(() => { scheduled = false; update(); });
    }
    update();
    const main = document.querySelector('main');
    if (main) new MutationObserver(records => {
        const structure = 'table,tr,thead,tbody,td,th,input,select,textarea,.table-responsive';
        if (records.some(record => [...record.addedNodes, ...record.removedNodes].some(node =>
            node.nodeType === 1 && (node.matches(structure) || node.querySelector(structure))))) schedule();
    }).observe(main, { childList: true, subtree: true });
    window.addEventListener('resize', schedule);
    phone.addEventListener('change', schedule);
})();
