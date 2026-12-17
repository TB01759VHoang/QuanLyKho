(() => {
    const reveal = () => {
        const id = location.hash.slice(1);
        if (!['work-details','my-sales'].includes(id)) return;
        const block = document.getElementById(id);
        const details = block?.closest('details');
        if (details) {
            details.open = true;
            block.scrollIntoView({block:'start'});
        }
    };
    window.addEventListener('hashchange', reveal);
    document.querySelectorAll('a[href="#work-details"],a[href="#my-sales"]').forEach(link=>
        link.addEventListener('click',()=>{ if(link.hash===location.hash) reveal(); }));
    reveal();
    const field = document.querySelector('[data-flow] .flow-field');
    if (!field) return;
    const slider = field.querySelector('input');
    const cursor = field.querySelector('.flow-cursor');
    const output = field.closest('.movement').querySelector('output');
    const series = JSON.parse(slider.dataset.series);
    function paint(index) {
        const [day, incoming, outgoing] = series[index];
        const x = 600 * index / (series.length - 1);
        cursor.setAttribute('x1', x);
        cursor.setAttribute('x2', x);
        const message = 'Đến ' + day + ' · Nhập ' + incoming + ' · Xuất ' + outgoing;
        slider.setAttribute('aria-valuetext', message);
        output.textContent = message;
    }
    function point(e) {
        const box = field.getBoundingClientRect();
        slider.value = Math.round((e.clientX - box.left) / box.width * (series.length - 1));
        paint(slider.valueAsNumber);
    }
    slider.addEventListener('input', () => paint(slider.valueAsNumber));
    slider.addEventListener('pointermove', e => { if (e.pointerType === 'mouse' && !slider.matches(':focus-visible')) point(e); });
    slider.addEventListener('click', e => { if (e.detail) point(e); });
    paint(slider.valueAsNumber);
})();
