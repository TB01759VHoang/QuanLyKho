(() => {
 'use strict';
 const rows=document.getElementById('request-lines');
 const form=document.querySelector('[data-department-request-form]');
 if(!rows||!form)return;
 const status=form.querySelector('[data-request-check-status]');
 let timer,controller,sequence=0,lastSignature;
 const search=form.querySelector('#find-item'),result=form.querySelector('#find-result');
 const norm=s=>s.trim().toLowerCase().normalize('NFD').replace(/[\u0300-\u036f]/g,'').replace(/đ/g,'d');
 function filter(){
  const q=norm(search.value);
  let found=0;
  for(const sel of rows.querySelectorAll('select')){
   for(const option of sel.options){
    const match=norm(option.text).includes(q);
    option.hidden=option.value!=='0'&&!option.selected&&!match;
    if(sel===rows.querySelector('select')&&option.value!=='0'&&match)found++;
   }
  }
  result.textContent=q?(found?found+' kết quả · Mở ô sản phẩm để chọn.':'Không tìm thấy sản phẩm.'):'';
 }
 search?.addEventListener('input',filter);
 search?.addEventListener('keydown',e=>{if(e.key==='Enter'){e.preventDefault();rows.querySelector('select')?.focus();}});
 form.addEventListener('invalid',e=>{const d=e.target.closest('details');if(d)d.open=true;},true);
 function updateRow(row){
  const product=row.querySelector('select'),quantity=row.querySelector('input');
  const old=row.querySelector('[data-original]');
  if(old) old.hidden=product.value!==old.dataset.original;
  quantity.min=product.value==='0'?'0':'1';
  const data=product.selectedOptions[0]?.dataset;
  row.querySelector('[data-request-unit]').textContent=(data?.unit||'—')+(data?.conversion?' · '+data.conversion+(Number(quantity.value)>0?' · Tổng '+quantity.value+' '+data.unit:''):'');
 }
 async function checkShortages(current){
  if(current!==sequence)return;
  const warehouse=form.querySelector('[name="WarehouseId"]');
  if(!warehouse.value){status.textContent='Chọn kho cấp để kiểm tra khả năng đáp ứng.';return;}
  controller=new AbortController();
  try{
   const body=new URLSearchParams();
   for(const [key,value] of new FormData(form)){
    if(key==='WarehouseId'||key==='__RequestVerificationToken'||/^Lines\[\d+\]\.(ProductId|Quantity)$/.test(key))body.append(key,value);
   }
   const response=await fetch(form.dataset.shortageUrl,{method:'POST',body,signal:controller.signal,headers:{'Accept':'application/json'}});
   if(!response.ok)throw new Error('Check unavailable');
   const result=await response.json();
   if(current!==sequence)return;
   const shortages=new Set(result.shortageProductIds.map(String));
   rows.querySelectorAll('tr').forEach(row=>{
    const product=row.querySelector('select'),quantity=row.querySelector('input');
    row.querySelector('[data-request-shortage]').textContent=Number(quantity.value)>0&&shortages.has(product.value)?'Kho chưa đủ hàng để đáp ứng số lượng yêu cầu.':'';
   });
   if(shortages.size&&form.querySelector('.request-options'))form.querySelector('.request-options').open=true;
   status.textContent=shortages.size?'Có sản phẩm chưa đủ hàng. Bạn vẫn có thể gửi để duyệt. Kho sẽ làm theo lựa chọn nhận hàng của bạn.':'Đã kiểm tra khả năng đáp ứng. Kho sẽ xác nhận lại khi cấp hàng.';
  }catch(error){
   if(error.name!=='AbortError'&&current===sequence)status.textContent='Chưa kiểm tra được khả năng đáp ứng. Hệ thống sẽ kiểm tra lại sau khi lưu yêu cầu.';
  }
 }
 function schedule(){
  const signature=JSON.stringify([form.querySelector('[name="WarehouseId"]').value,...[...rows.querySelectorAll('select,input')].map(input=>input.value)]);
  // A blur after typing fires change again. Keep the displayed warning and submit button in place.
  if(signature===lastSignature)return;
  lastSignature=signature;
  clearTimeout(timer);controller?.abort();sequence++;
  rows.querySelectorAll('[data-request-shortage]').forEach(node=>node.textContent='');
  status.textContent='';
  const current=sequence;timer=setTimeout(()=>checkShortages(current),350);
 }
 rows.querySelectorAll('tr').forEach(updateRow);
 form.addEventListener('change',event=>{
  if(event.target.matches('#request-lines select'))updateRow(event.target.closest('tr'));
  if(event.target.matches('#request-lines select,#request-lines input,[name="WarehouseId"]'))schedule();
 });
 rows.addEventListener('input',event=>{if(event.target.matches('input')){updateRow(event.target.closest('tr'));schedule();}});
 document.getElementById('add-request-line')?.addEventListener('click',function(){
  const count=rows.children.length;
  if(count>=50){this.disabled=true;return;}
  const row=rows.firstElementChild.cloneNode(true);
  row.querySelector('[data-original]')?.remove();
  for(const element of row.querySelectorAll('select,input')){
   element.name=element.name.replace(/Lines\[\d+\]/,'Lines['+count+']');
   const prefix=element.tagName==='SELECT'?'product-':'qty-';element.id=prefix+count;element.value='0';
  }
  const labels=row.querySelectorAll('label');
  labels[0].htmlFor='product-'+count;labels[0].textContent='Sản phẩm dòng '+(count+1);
  labels[1].htmlFor='qty-'+count;labels[1].textContent='Số lượng dòng '+(count+1);
  const message=row.querySelector('[data-request-shortage]');message.id='shortage-'+count;message.textContent='';
  row.querySelector('input').setAttribute('aria-describedby',message.id);
  updateRow(row);rows.append(row);if(search){search.value="";filter();}row.querySelector("select").focus();
  if(rows.children.length>=50)this.disabled=true;
  schedule();
 });
 if(form.querySelector('[name="WarehouseId"]').value)schedule();
})();
