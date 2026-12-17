(() => {
 const body=document.querySelector("#order-lines tbody"),add=document.querySelector("#add-line");
 if(!body||!add)return;
 const filter=document.querySelector("[data-product-filter]");
 const salesOrder = body.closest("table").hasAttribute("data-sale-prices");
 const availableUnits = document.querySelector("#order-unit-options")?.content.querySelectorAll("option") ?? [];
 function setUnitOptions(row, reset = false) {
  const units = row.querySelector("[data-transaction-unit]");
  if (!units) return;
  const selected = reset ? "0" : units.value;
  const productId = row.querySelector('select[name$=".ProductId"]').value;
  const saved = units.querySelector("[data-saved-unit]");
  const choices = [...availableUnits].filter(option => option.dataset.product === productId);
  if (saved?.dataset.product === productId) {
   const current = choices.find(option => option.value === saved.value);
   if (current) {
    saved.dataset.unitPrice = current.dataset.unitPrice;
    choices.splice(choices.indexOf(current), 1);
   }
   choices.unshift(saved);
  }
  units.replaceChildren(new Option("Đơn vị cơ sở","0"), ...choices.map(option => option.cloneNode(true)));
  units.value = choices.some(option => option.value === selected) ? selected : "0";
 }
 const money = value => {
  const cents = (value + 50n) / 100n;
  const whole = (cents / 100n).toLocaleString("vi-VN");
  const fractional = cents % 100n;
  const decimals = fractional === 0n ? "" : "," + fractional.toString().padStart(2, "0");
  return whole + decimals + (salesOrder ? " đ" : "");
 };
 const scaled=raw=>/^\d+(\.\d{1,2})?$/.test(raw)?BigInt(raw.split(".")[0])*100n+BigInt((raw.split(".")[1]||"").padEnd(2,"0")):0n;
 function refresh(){
  let count=0,total=0n;
  [...body.rows].forEach(row=>{
   const product=row.querySelector('select[name$=".ProductId"]');
   if(product?.value){count++;total+=scaled(row.querySelector('input[name$=".Quantity"]').value)*scaled(row.querySelector('input[name$=".UnitPrice"]').value);}
   if(product){const query=(filter?.value||"").trim().toLocaleLowerCase("vi");[...product.options].forEach(option=>option.hidden=!!(option.value && option.value!==product.value && !option.text.toLocaleLowerCase("vi").includes(query)));}
   const listed = row.querySelector("[data-listed-price]");
   const option = product?.selectedOptions[0];
   const unit = row.querySelector("[data-transaction-unit]")?.selectedOptions[0];
   const price = unit?.value > 0 ? unit.dataset.unitPrice : option?.dataset.listPrice;
   if(listed) listed.textContent = price
    ? "Niêm yết " + money(scaled(price)*100n) + " / " + (unit?.value > 0 ? unit.dataset.unitLabel || unit.textContent : option.dataset.unit)
    : "";
  });
  document.querySelector("[data-summary-count]")?.replaceChildren(document.createTextNode(String(count)));
  const totalOutput=document.querySelector("[data-summary-total]");if(totalOutput)totalOutput.textContent=money(total);
  const warehouse=document.querySelector("[data-order-warehouse]"),label=document.querySelector("[data-summary-warehouse]");
  if(label&&warehouse)label.textContent=warehouse.value?warehouse.selectedOptions[0].text.split(" · ")[0]:"Chưa chọn";
  [...body.querySelectorAll(".remove-line")].forEach(button=>button.disabled=body.rows.length===1);
  add.disabled=body.rows.length>=50;
  const form=document.querySelector('.order-form');
  if(form){
   const filled=!!form.querySelector('[data-order-partner]')?.value && !!form.querySelector('[data-order-warehouse]')?.value;
   const current=!filled?0:count?2:1;
   document.querySelectorAll('.workflow li').forEach((step,index)=>{
    step.classList.toggle('current',index===current);step.classList.toggle('done',index<current);
    if(index===current)step.setAttribute('aria-current','step');else step.removeAttribute('aria-current');
   });
  }
 }
 function renumber(){
  [...body.rows].forEach((row,index)=>{
   row.querySelectorAll("input,select").forEach(input=>{
    input.name=input.name.replace(/Lines\[\d+\]/,"Lines["+index+"]");input.id=input.id.replace(/Lines_\d+__/,"Lines_"+index+"__");
    const label=input.getAttribute("aria-label");if(label)input.setAttribute("aria-label",label.replace(/\d+$/,String(index+1)));
   });
   row.querySelectorAll("[data-valmsg-for]").forEach(span=>span.setAttribute("data-valmsg-for",span.getAttribute("data-valmsg-for").replace(/Lines\[\d+\]/,"Lines["+index+"]")));
   const remove=row.querySelector(".remove-line");if(remove)remove.setAttribute("aria-label","Xóa dòng "+(index+1));
  });refresh();
 }
 add.addEventListener("click",()=>{
  if(body.rows.length>=50)return;
  const copy=body.rows[0].cloneNode(true);
  copy.querySelectorAll("input").forEach(input=>input.value=input.name.endsWith(".Quantity")?"1":"0");
  copy.querySelectorAll("select").forEach(select=>select.selectedIndex=0);
  copy.querySelector("[data-saved-unit]")?.remove();
  setUnitOptions(copy,true);
  copy.querySelectorAll(".input-validation-error").forEach(field=>field.classList.remove("input-validation-error"));
  copy.querySelectorAll("[data-valmsg-for]").forEach(span=>{span.textContent="";span.classList.remove("field-validation-error");span.classList.add("field-validation-valid");});
  body.append(copy);renumber();copy.querySelector("select").focus();
 });
 body.addEventListener("click",event=>{const button=event.target.closest(".remove-line");if(!button||body.rows.length===1)return;button.closest("tr").remove();renumber();});
 if (salesOrder) {
  const stepValues = document.querySelector("#order-lines");
  function stepWhole(input, up) {
   const cents = scaled(input.value);
   const whole = cents / 100n;
   const minimum = BigInt(input.dataset.stepMin);
   const next = up ? whole + 1n : cents % 100n === 0n ? whole - 1n : whole;
   input.value = String(next < minimum ? minimum : next);
   input.dispatchEvent(new Event("input", { bubbles: true }));
  }
  stepValues.addEventListener("click", event => {
   const arrow = event.target.closest("button[data-whole-step]");
   if (!arrow) return;
   const input = arrow.closest(".input-group").querySelector("[data-step-min]");
   stepWhole(input, arrow.dataset.wholeStep === "up");
   input.focus();
  });
  stepValues.addEventListener("keydown", event => {
   if (!event.target.matches("[data-step-min]") || !["ArrowUp", "ArrowDown"].includes(event.key)) return;
   event.preventDefault();
   stepWhole(event.target, event.key === "ArrowUp");
  });
 }
 document.querySelector(".order-form")?.addEventListener("input",refresh);
 document.querySelector(".order-form")?.addEventListener("change",event=>{
  if (event.target.matches('select[name$=".ProductId"],[data-transaction-unit]')) {
   const row = event.target.closest("tr");
   const price = row.querySelector('input[name$=".UnitPrice"]');
   const units = row.querySelector("[data-transaction-unit]");
   if (event.target.matches('select[name$=".ProductId"]')) {
    const formerUnit = units?.value;
    setUnitOptions(row,true);
    if (salesOrder) price.value = event.target.selectedOptions[0]?.dataset.listPrice || "";
    else if (formerUnit > 0) price.value = "";
   } else if (salesOrder) {
    const choice = units.selectedOptions[0];
    const base = row.querySelector("[data-sell-product]").selectedOptions[0];
    price.value = (choice.value > 0 ? choice.dataset.unitPrice : base?.dataset.listPrice) || "";
   } else {
    price.value = "";
   }
  }
  refresh();
 });
 [...body.rows].forEach(row=>setUnitOptions(row));
 refresh();
})();




