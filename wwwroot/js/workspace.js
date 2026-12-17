(() => {
 const dialog=document.querySelector("#command-dialog"),input=document.querySelector("#command-query"),results=document.querySelector("#command-results");
 if(dialog && input && results){
  const routes=[...document.querySelectorAll('nav[aria-label="Điều hướng chính"] a')].map(a=>({name:a.textContent.trim(),keywords:a.dataset.keywords||'',href:a.getAttribute("href"),icon:a.querySelector("svg")?.cloneNode(true)}));
  const normalize=s=>s.toLocaleLowerCase("vi").normalize("NFD").replace(/[\u0300-\u036f]/g,"").replace(/đ/g,"d");
  const product=document.querySelector("#command-product");
  const draw=()=>{
   results.replaceChildren();
   const query=input.value.trim(),needle=normalize(query);
   for(const row of routes.filter(r=>normalize(r.name+" "+r.keywords).includes(needle)).slice(0,8)){
    const link=document.createElement("a");link.href=row.href;
    if(row.icon)link.append(row.icon.cloneNode(true));
    const label=document.createElement("span");label.textContent=row.name;link.append(label);results.append(link);
   }
   if(product){const url=new URL(product.href,location.origin);url.searchParams.set("search",query);product.href=url.pathname+url.search;product.querySelector("span").textContent=query?'Tìm sản phẩm “'+query+'”':"Xem tất cả sản phẩm";}
   if(!results.children.length && !product){const p=document.createElement("p");p.className="empty-state";p.textContent="Không tìm thấy màn hình phù hợp.";results.append(p);}
  };
  const open=()=>{if(!dialog.open){dialog.showModal();input.value="";draw();input.focus();}};
  document.querySelectorAll("[data-command-open]").forEach(button=>button.addEventListener("click",open));
  document.addEventListener("keydown",event=>{if((event.ctrlKey||event.metaKey)&&event.key.toLowerCase()==="k"){event.preventDefault();open();}});
  input.addEventListener("input",draw);
  dialog.addEventListener("keydown",event=>{
   const links=[...results.querySelectorAll("a"),...(product?[product]:[])],index=links.indexOf(document.activeElement);
   if(event.key==="ArrowDown"||event.key==="ArrowUp"){event.preventDefault();const step=event.key==="ArrowDown"?1:-1;links[index<0?(step>0?0:links.length-1):(index+step+links.length)%links.length]?.focus();}
   if(event.key==="Enter" && event.target===input){event.preventDefault();links[0]?.click();}
  });
  dialog.addEventListener("click",event=>{if(event.target===dialog){const bounds=dialog.getBoundingClientRect();if(event.clientX<bounds.left||event.clientX>bounds.right||event.clientY<bounds.top||event.clientY>bounds.bottom)dialog.close();}});
 }
 document.querySelectorAll("[data-password-toggle]").forEach(button=>button.addEventListener("click",()=>{
  const field=button.closest(".password-field").querySelector("input"),visible=field.type==="password";
  field.type=visible?"text":"password";button.setAttribute("aria-pressed",String(visible));button.setAttribute("aria-label",visible?"Ẩn mật khẩu":"Hiện mật khẩu");
 }));
 document.querySelector('[data-inspection-pass]')?.addEventListener('click',()=>{
  document.querySelectorAll('[data-inspection-quantity]').forEach(good=>{
   good.value=good.dataset.inspectionQuantity;
   const bad=good.closest('tr').querySelector('input[name$=".BadQuantity"]');if(bad)bad.value='0';
  });
 });
 document.querySelectorAll('.table-responsive').forEach(region=>{
  if(region.scrollWidth>region.clientWidth){region.tabIndex=0;if(!region.hasAttribute('aria-label'))region.setAttribute('aria-label','Bảng dữ liệu, cuộn ngang để xem thêm');}
 });
 const error=document.querySelector(".validation-summary-errors");
 if(error){error.setAttribute("tabindex","-1");error.focus({preventScroll:true});}
 // Run after form-level validation and the document confirmation dialog.
 const pending=new WeakSet();
 window.addEventListener("submit",event=>{
  const form=event.target;
  if(event.defaultPrevented || form.method!=="post")return;
  if(pending.has(form)){event.preventDefault();return;}
  pending.add(form);
  const button=event.submitter;
  button?.setAttribute("aria-busy","true");
  button?.classList.add("is-submitting");
  const reset=()=>{
   pending.delete(form);
   button?.removeAttribute("aria-busy");
   button?.classList.remove("is-submitting");
  };
  setTimeout(reset,12000);
  window.addEventListener("pageshow",reset,{once:true});
 });
})();


