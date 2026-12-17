(() => {
    const dialog = document.getElementById('demo-accounts-dialog');
    const trigger = document.querySelector('[data-demo-open]');
    if (!dialog || !trigger) return;
    const find = name => dialog.querySelector(`[data-demo-${name}]`);
    const search = dialog.querySelector('#demo-account-search');
    const list = find('list');
    const phone = window.matchMedia('(max-width: 767.98px), (max-width: 991.98px) and (max-height: 500px)');
    let accounts = [], selected = null, request = null;
    const normalize = value => value.normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/đ/g, 'd').replace(/Đ/g, 'D').toLocaleLowerCase('vi');
    const node = (tag, text, className) => {
        const element = document.createElement(tag);
        element.textContent = text;
        if (className) element.className = className;
        return element;
    };

    function select(account, showDetails = true) {
        selected = account;
        dialog.dataset.demoView = showDetails ? 'detail' : 'list';
        find('detail').hidden = false;
        find('placeholder').hidden = true;
        find('avatar').textContent = account.fullName.split(' ').at(-1).slice(0, 1).toLocaleUpperCase('vi');
        find('name').textContent = account.fullName;
        find('username').textContent = `@${account.userName}${account.isCurrent ? ' · Đang đăng nhập' : ''}`;
        find('roles').replaceChildren(...(account.roles.length ? account.roles : ['Chưa phân vai trò']).map(role => node('span', role)));
        find('department').textContent = account.department || 'Chưa gắn phòng ban';
        find('warehouses').textContent = account.allWarehouses ? 'Tất cả kho' : account.warehouses.join('; ') || 'Chưa được phân công kho';
        find('functions').replaceChildren(...(account.functions.length ? account.functions : ['Chưa được cấp quyền nghiệp vụ.']).map(text => node('li', text)));
        find('notes').replaceChildren(...account.scopeNotes.map(text => node('p', text)));
        find('user-id').value = account.id;
        find('login').disabled = !account.canLogin;
        find('login-label').textContent = `Đăng nhập bằng ${account.fullName}`;
        find('unavailable').textContent = account.unavailableReason || '';
        find('unavailable').hidden = account.canLogin;
        list.querySelectorAll('button').forEach(button => button.setAttribute('aria-pressed', String(Number(button.dataset.accountId) === account.id)));
        if (phone.matches && showDetails) {
            search.blur();
            find('detail').querySelector('.demo-detail-scroll').scrollTop = 0;
            find('name').focus({ preventScroll: true });
        }
    }

    function render() {
        const query = normalize(search.value.trim());
        const filtered = accounts.filter(account => normalize([account.userName, account.fullName, ...account.roles, account.department || ''].join(' ')).includes(query));
        list.replaceChildren(...filtered.map(account => {
            const item = node('li', '');
            const button = node('button', '', 'demo-account-option');
            button.type = 'button';
            button.dataset.accountId = account.id;
            button.setAttribute('aria-pressed', String(selected?.id === account.id));
            const caption = node('span', '', 'demo-account-caption');
            caption.append(node('strong', account.fullName), node('span', account.roles.join(' · ') || 'Chưa phân vai trò'),
                node('small', account.department || 'Chưa gắn phòng ban'), node('small', `@${account.userName}`));
            button.append(node('span', account.fullName.split(' ').at(-1).slice(0, 1).toLocaleUpperCase('vi'), 'demo-list-avatar'), caption);
            if (!account.canLogin) button.append(node('span', 'Đã khóa', 'demo-account-state'));
            else if (account.isCurrent) button.append(node('span', 'Đang dùng', 'demo-account-state'));
            button.addEventListener('click', () => select(account));
            item.append(button);
            return item;
        }));
        find('count').textContent = `${filtered.length}/${accounts.length}`;
        find('empty').hidden = filtered.length !== 0;
    }

    async function load() {
        request?.abort();
        const active = new AbortController();
        request = active;
        find('status').hidden = false;
        find('status').textContent = 'Đang tải tài khoản…';
        find('body').hidden = true;
        find('error').hidden = true;
        try {
            const response = await fetch(dialog.dataset.accountsUrl, { signal: active.signal, cache: 'no-store', credentials: 'same-origin', headers: { Accept: 'application/json' } });
            if (!response.ok) throw new Error('Accounts unavailable');
            const data = await response.json();
            if (active.signal.aborted || !dialog.open) return;
            accounts = data;
            search.value = '';
            selected = null;
            find('detail').hidden = true;
            find('placeholder').hidden = false;
            render();
            find('body').hidden = false;
            find('status').hidden = true;
            const initial = accounts.find(account => account.isCurrent) || accounts.find(account => account.canLogin) || accounts[0];
            if (initial) select(initial, false);
            if (!phone.matches && window.matchMedia('(hover: hover) and (pointer: fine)').matches) search.focus();
        } catch (error) {
            if (active.signal.aborted) return;
            find('status').hidden = true;
            find('error').hidden = false;
        }
    }

    trigger.addEventListener('click', () => {
        if (dialog.open) return;
        dialog.dataset.demoView = 'list';
        dialog.showModal();
        fitViewport();
        document.body.classList.add('demo-picker-open');
        load();
    });
    find('close').addEventListener('click', () => dialog.close());
    find('retry').addEventListener('click', load);
    find('back').addEventListener('click', () => {
        dialog.dataset.demoView = 'list';
        const option = list.querySelector(`[data-account-id="${selected?.id}"]`);
        option?.scrollIntoView({ block: 'nearest' });
        option?.focus({ preventScroll: true });
    });
    function fitViewport() {
        if (!dialog.open || !window.visualViewport) return;
        dialog.style.setProperty('--demo-viewport-height', `${window.visualViewport.height}px`);
        dialog.style.setProperty('--demo-viewport-top', `${window.visualViewport.offsetTop}px`);
    }
    window.visualViewport?.addEventListener('resize', fitViewport);
    window.visualViewport?.addEventListener('scroll', fitViewport);
    dialog.addEventListener('keydown', event => {
        if (event.key === 'Escape') { event.preventDefault(); dialog.close(); }
    }, true);
    dialog.addEventListener('close', () => {
        request?.abort();
        document.body.classList.remove('demo-picker-open');
        trigger.focus();
    });
    dialog.addEventListener('click', event => {
        const rect = dialog.getBoundingClientRect();
        if (event.target === dialog && (event.clientX < rect.left || event.clientX > rect.right || event.clientY < rect.top || event.clientY > rect.bottom)) dialog.close();
    });
    search.addEventListener('input', render);
    find('form').addEventListener('submit', event => {
        if (!selected?.canLogin || find('login').disabled) { event.preventDefault(); return; }
        find('login').disabled = true;
        find('login-label').textContent = 'Đang đăng nhập…';
    });
    window.addEventListener('pageshow', () => { if (selected) select(selected, dialog.dataset.demoView === 'detail'); });
})();
