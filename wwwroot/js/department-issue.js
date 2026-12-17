(() => {
    'use strict';
    const form=document.querySelector('[data-issue-lines]');
    if(!form) return;
    const status=document.querySelector('[data-scan-status]');
    const mode=document.querySelector('[data-scan-mode]');
    function applyMode(){
        stop();
        const manual=mode.value==='manual';
        for(const panel of form.querySelectorAll('[data-bin] details')){
            panel.hidden=manual;
            if(manual||mode.value==='scan')panel.open=!manual;
            for(const input of panel.querySelectorAll('input'))input.disabled=manual;
        }
        status.textContent=manual?'Mã quét tạm thời không gửi đi. Hãy đối chiếu ô đã chọn.':'';
    }
    mode?.addEventListener('change',applyMode);
    const camera=document.querySelector('[data-scanner]');
    const video=camera.querySelector('video');
    const hasCamera=window.isSecureContext && 'BarcodeDetector' in window && !!navigator.mediaDevices?.getUserMedia;
    let sequence=100, session=0;
    if(hasCamera) form.querySelectorAll('[data-camera]').forEach(button=>button.hidden=false);
    function updateTotal(group) {
        const fields=[...group.querySelectorAll('[data-qty]')];
        const total=fields.reduce((n,input)=>n+(input.valueAsNumber||0),0);
        const max=Number(fields[0].max);
        const out=group.querySelector('[data-issue-total]');
        out.classList.toggle('text-danger',total>max);
        out.textContent='Tổng cấp '+total+' / '+max+(total>max?' · Dư '+(total-max):' · Còn '+(max-total));
    }
    form.querySelectorAll('[data-issue-product]').forEach(updateTotal);
    function validate(row,final=false,allScan=false) {
        if(mode?.value==='manual')return true;
        const product=row.querySelector('[data-scan-product]').value.trim();
        const bin=row.querySelector('[data-scan-bin]').value.trim();
        const select=row.querySelector('[data-location]');
        const codes=JSON.parse(row.closest('fieldset').dataset.codes);
        const error=row.querySelector('[data-bin-error]');
        let message='';
        if(product && !codes.includes(product)) message='Mã hàng không khớp. Kiểm tra '+codes[0]+'.';
        else if(bin && select.selectedOptions[0]?.dataset.code!==bin) message=select.selectedOptions[0]?.dataset.code?'Mã ô không khớp. Cần quét '+select.selectedOptions[0].dataset.code+'.':'Mã ô không có hàng để cấp.';
        else if(final && (!!product!==!!bin)) message='Cần quét cả mã hàng và mã ô, hoặc xóa cả hai để chọn ô thủ công.';
        else if(final && allScan && Number(row.querySelector('[data-qty]').value)>0 && !product)
            message='Đợt này đang quét mã. Cần quét cả mã hàng và ô cho mọi dòng cấp.';
        const badBin=!!product && codes.includes(product) && (!bin || select.selectedOptions[0]?.dataset.code!==bin);
        row.dataset.errorField=badBin?'[data-scan-bin]':'[data-scan-product]';
        error.textContent=message;
        if(message) row.querySelector('details').open=true;
        return !message;
    }
    form.addEventListener('input',e=>{
        const row=e.target.closest('[data-bin]');
        if(!row) return;
        if(e.target.matches('[data-qty]'))updateTotal(row.closest('fieldset'));
        if(e.target.matches('[data-scan-bin]')){
            const select=row.querySelector('[data-location]');
            const matches=[...select.options].filter(o=>o.dataset.code===e.target.value.trim());
            if(matches.length===1 && select.value==='0') select.value=matches[0].value;
        }
        validate(row);
    });
    form.addEventListener('keydown',e=>{
        if(e.key!=='Enter'||!e.target.matches('[data-scan-product],[data-scan-bin]'))return;
        e.preventDefault();
        const row=e.target.closest('[data-bin]');
        if(validate(row)) row.querySelector(e.target.matches('[data-scan-product]')?'[data-scan-bin]':'[data-qty]').focus();
    });
    function stop(){
        session++;
        video.srcObject?.getTracks().forEach(track=>track.stop());
        video.srcObject=null;
        camera.hidden=true;
    }
    window.addEventListener('pagehide',stop);
    document.addEventListener('visibilitychange',()=>{if(document.hidden)stop()});
    camera.querySelector('button').addEventListener('click',stop);
    async function scan(input){
        stop();
        const id=session;
        status.textContent='';
        try {
            const detector=new BarcodeDetector();
            const stream=await navigator.mediaDevices.getUserMedia({video:{facingMode:{ideal:'environment'}},audio:false});
            if(id!==session){stream.getTracks().forEach(t=>t.stop());return}
            video.srcObject=stream;
            camera.hidden=false;
            camera.scrollIntoView({block:'nearest'});
            await video.play();
            while(session===id){
                const [result]=await detector.detect(video);
                if(session!==id)return;
                if(result){
                    stop();
                    input.value=result.rawValue;
                    input.dispatchEvent(new Event('input',{bubbles:true}));
                    input.focus();
                    break;
                }
                await new Promise(resolve=>setTimeout(resolve,160));
            }
        } catch {
            if(session===id){stop();status.textContent='Không đọc được camera. Dùng máy quét hoặc nhập mã trực tiếp.';}
        }
    }
    form.addEventListener('click',e=>{
        const button=e.target.closest('button');
        if(!button)return;
        if(button.matches('[data-camera]')) scan(button.previousElementSibling);
        if(button.matches('[data-remove-bin]')){stop();const group=button.closest('fieldset');button.closest('[data-bin]').remove();updateTotal(group);}
        if(!button.matches('[data-add-bin]'))return;
        const group=button.closest('fieldset');
        if(group.querySelectorAll('[data-bin]').length>=group.querySelector('[data-location]').options.length-1){
            status.textContent='Đã có đủ dòng cho các ô khả dụng của mặt hàng.';return;
        }
        if(form.querySelectorAll('[data-bin]').length>=100){status.textContent='Vui lòng chia thành nhiều đợt cấp.';return;}
        const row=group.querySelector('[data-bin]').cloneNode(true);
        const n=++sequence;
        for(const input of row.querySelectorAll('input,select')){
            if(input.id){
                const label=row.querySelector('label[for="'+input.id+'"]');
                input.id=input.id.replace(/-\d+$/,'-'+n);
                label.htmlFor=input.id;
            }
            input.name=input.name.replace(/\[\d+\]/,'['+n+']');
            if(input.name==='lines.Index')input.value=n;
            else if(input.type!=='hidden')input.value=input.matches('[data-qty],[data-location]')?'0':'';
        }
        row.querySelector('[data-remove-bin]').hidden=false;
        row.querySelector('[data-bin-error]').textContent='';
        button.before(row);
        row.querySelector('select').focus();
    });
    form.addEventListener('submit',e=>{
        stop();
        const active=[...form.querySelectorAll('[data-bin]')].filter(r=>Number(r.querySelector('[data-qty]').value)>0);
        const scans=mode?.value==='scan'||active.some(r=>[...r.querySelectorAll('[data-scan-product],[data-scan-bin]')].some(i=>i.value.trim()));
        status.textContent='';
        if(scans&&mode?.value!=='manual')for(const r of active)validate(r,true,true);
        if(!active.length){e.preventDefault();status.textContent='Nhập số thực cấp ở ít nhất một dòng.';return}
        const totals=new Map(),bins=new Set();
        for(const row of active){
            if(!validate(row,true,scans)){
                e.preventDefault();
                row.querySelector(row.dataset.errorField).focus();
                return;
            }
            const item=row.closest('fieldset'),qty=row.querySelector('[data-qty]'),bin=row.querySelector('[data-location]');
            const key=row.querySelector('input[name$=".LineId"]').value+'-'+bin.value;
            const sum=(totals.get(item)||0)+Number(qty.value);
            totals.set(item,sum);
            if(bin.value==='0'||bins.has(key)||sum>Number(qty.max)){
                e.preventDefault();
                status.textContent=bin.value==='0'?'Chọn ô nguồn.':bins.has(key)?'Ô này đã được chọn cho cùng sản phẩm.':'Tổng cấp '+sum+' vượt số còn chờ '+qty.max+'.';
                (sum>Number(qty.max)?qty:bin).focus();
                return;
            }
            bins.add(key);
        }
        if(!e.defaultPrevented&&form.dataset.lookup)
            history.replaceState(history.state,'',form.dataset.lookup);
    });
})();
