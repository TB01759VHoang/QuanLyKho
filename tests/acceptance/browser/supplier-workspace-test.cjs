const {chromium}=require(process.argv[2]);
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
(async()=>{
 const tag=process.env.QLK_SUPPLIER_TAG||Date.now().toString(),fixtures=process.env.QLK_SUPPLIER_FIXTURES,base='http://127.0.0.1:51863';
 const b=await chromium.launch({headless:true,executablePath:process.env.QLK_EDGE_PATH||'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe'});
 try{
  const p=await b.newPage({viewport:{width:1440,height:1000}}),errors=[];p.on('response',r=>{if(r.status()>=500)errors.push(r.url());});
  const go=x=>p.goto(new URL(x,base).href),label=x=>p.getByLabel(x,{exact:true}),button=x=>p.getByRole('button',{name:x,exact:true});
  const settled=()=>p.waitForLoadState('networkidle');
  const data=()=>p.locator('#main form[method="post"]').first().evaluate(f=>{const values={};for(const [key,value] of new FormData(f)){if(!(key in values))values[key]=value;}return values;});
  const body=async response=>p.evaluate(html=>new DOMParser().parseFromString(html,'text/html').body.textContent,await response.text());
  const login=async(user)=>{await go('/Account/Login');await label('Tên đăng nhập').fill(user);await label('Mật khẩu').fill('123456');await button('Đăng nhập').click();await p.getByRole('heading',{name:'Tổng quan kho',exact:true}).waitFor();};
  await login('admin');
  await go('/Suppliers');await p.getByText('Quản lý nhóm nhà cung cấp',{exact:true}).click();await label('Tên nhóm mới').fill('Nhóm NCC '+tag);await button('Thêm nhóm').click();await settled();
  await go('/Suppliers/Edit');assert.equal(await label('Mã nhà cung cấp').inputValue(),'');assert.notEqual(await label('Mã nhà cung cấp').getAttribute('readonly'),null);
  const name='Nhà cung cấp nghiệp vụ '+tag;await label('Tên nhà cung cấp').fill(name);await label('Nhóm nhà cung cấp').selectOption({label:'Nhóm NCC '+tag});await label('Điện thoại').fill('0901234567');await label('Email').fill('supplier@example.test');await label('Tên pháp lý').fill('Công ty TNHH nghiệp vụ '+tag);await label('Mã số thuế').fill('TEST-'+tag);await label('Kỳ hạn thanh toán (ngày)').fill('30');await label('Hạn mức công nợ thỏa thuận (VND)').fill('50000000');await label('Giá trị đơn tối thiểu (VND)').fill('500000');await label('Thời gian giao mặc định (ngày)').fill('3');await label('Chính sách đổi trả').fill('Đổi hàng lỗi trong 7 ngày');await label('Chính sách bảo hành').fill('Bảo hành 12 tháng');await button('Lưu nhà cung cấp').click();await settled();
  const code=new URL(p.url()).searchParams.get('search');assert.ok(code,await p.locator('#main').innerText());assert.match(code,/^NCC-\d{6,}$/);await p.getByRole('link',{name:'Xem chi tiết '+code,exact:true}).click();await settled();
  const detail=p.url(),id=new URL(detail).pathname.split('/').pop();fs.writeFileSync('supplier-test-id.txt',id);
  const item=async(kind)=>{await go('/Suppliers/Item?supplierId='+id+'&kind='+kind);};
  const save=async()=>{await button('Lưu thông tin').click();await settled();assert.ok(!p.url().includes('/Item'),'Save failed: '+await p.locator('#main').innerText());};
  await item('contact');await label('Họ tên người liên hệ').fill('Nguyễn Lan');await label('Chức vụ').fill('Kinh doanh');await label('Điện thoại').fill('0912345678');await label('Email').fill('lan@example.test');await label('Ưu tiên liên hệ / sử dụng').check();await save();
  await item('contact');await label('Họ tên người liên hệ').fill('Trần Minh');await label('Ưu tiên liên hệ / sử dụng').check();await save();assert.equal(await p.locator('.supplier-card').filter({hasText:'Ưu tiên'}).count(),1);
  await item('contact');await label('Họ tên người liên hệ').fill('Liên hệ tạm');await save();let contactLink=await p.getByRole('link',{name:'Sửa liên hệ Liên hệ tạm',exact:true}).getAttribute('href');assert.equal((await p.request.get(new URL(contactLink.replace('supplierId='+id,'supplierId=1'),base).href)).status(),404);p.once('dialog',d=>d.accept());await p.getByRole('button',{name:'Xóa liên hệ Liên hệ tạm',exact:true}).click();await settled();assert.equal(await p.getByRole('link',{name:'Sửa liên hệ Liên hệ tạm',exact:true}).count(),0);assert.equal(await p.getByRole('link',{name:'Sửa liên hệ Nguyễn Lan',exact:true}).count(),1);
  await item('address');await label('Loại địa chỉ').selectOption('RETURN');await label('Địa chỉ').fill('Kho nhận hàng trả, Hà Nội');await label('Ưu tiên liên hệ / sử dụng').check();await save();
  await item('bank');await label('Tên ngân hàng').fill('Ngân hàng minh họa');await label('Chi nhánh').fill('Hà Nội');await label('Số tài khoản').fill('00123456789');await label('Chủ tài khoản').fill('CONG TY NGHIEP VU');await label('Ưu tiên liên hệ / sử dụng').check();await save();assert.ok((await p.locator('#main').innerText()).includes('00123456789'));
  // The older aggregate version cannot overwrite data saved by another session/tab.
  await go('/Suppliers/Edit/'+id);const stale=await data();let current={...stale,Name:name+' cập nhật'};let r=await p.request.post(base+'/Suppliers/Edit/'+id,{form:current});assert.equal(r.status(),200);r=await p.request.post(base+'/Suppliers/Edit/'+id,{form:{...stale,Name:'KHÔNG ĐƯỢC GHI ĐÈ'}});assert.equal(r.status(),200);assert.match(await body(r),/Hồ sơ đã thay đổi/);await go('/Suppliers/Edit/'+id);assert.equal(await label('Tên nhà cung cấp').inputValue(),name+' cập nhật');assert.equal(await label('Mã nhà cung cấp').inputValue(),code);
  let duplicate=await data();duplicate.Name='Trùng thuế '+tag;duplicate.Version='';r=await p.request.post(base+'/Suppliers/Edit',{form:duplicate});assert.match(await body(r),/Mã số thuế đã được sử dụng/);
  assert.equal((await p.request.post(base+'/Suppliers/Group',{form:{name:'Không có token'}})).status(),400);
  // Imported source requires a manufacturing country; manual code spoofing remains ignored.
  await go('/Products/Edit');await label('Tên sản phẩm').fill('Mặt hàng nhập khẩu '+tag);await label('Danh mục').selectOption({index:1});await label('Đơn vị cơ sở').selectOption({index:1});await label('Nguồn hàng').selectOption('IMPORTED');await label('Giá niêm yết').fill('200000');let form=await data();r=await p.request.post(base+'/Products/Edit',{form:{...form,Code:'FORGED'}});assert.match(await p.evaluate(html=>new DOMParser().parseFromString(html,'text/html').body.textContent,await r.text()),/Nhập nước sản xuất/);await label('Nước sản xuất').fill('Nhật Bản');await button('Lưu sản phẩm').click();await settled();const sku=new URL(p.url()).searchParams.get('search');assert.match(sku,/^SP-\d{6,}$/);
  await go('/Products?search='+sku+'&origin=DOMESTIC');assert.equal(await p.locator('tbody tr').count(),0);await go('/Products?search='+sku+'&origin=IMPORTED');assert.equal(await p.locator('tbody tr').count(),1);
  await item('product');await label('Sản phẩm').selectOption({label:sku+' · Mặt hàng nhập khẩu '+tag});await label('Mã hàng của NCC').fill('VENDOR-001');await label('Giá mua thỏa thuận (VND / đơn vị cơ sở)').fill('123456');await label('Số lượng đặt tối thiểu (MOQ)').fill('10');await label('Bội số đặt hàng').fill('5');await label('Thời gian giao (ngày)').fill('7');await label('Giá có hiệu lực từ').fill('2026-11-01');await label('Giá có hiệu lực đến').fill('2027-11-01');await save();assert.match(await p.locator('#main').innerText(),/Nhật Bản/);
  await go('/Suppliers?search='+code+'&origin=IMPORTED');assert.equal(await p.locator('tbody tr').count(),1);await go('/Suppliers?search='+code+'&origin=DOMESTIC');assert.equal(await p.locator('tbody tr').count(),0);
  await item('product');await label('Sản phẩm').selectOption({label:sku+' · Mặt hàng nhập khẩu '+tag});r=await p.request.post(p.url(),{form:await data()});assert.match(await body(r),/Mặt hàng đã có/);
  await go(detail+'?tab=products&origin=DOMESTIC');assert.equal(await p.locator('tbody tr').count(),0);await go(detail+'?tab=products&origin=IMPORTED');assert.equal(await p.locator('tbody tr').count(),1);
  await p.getByRole('link',{name:'Lập đơn mua',exact:true}).click();await settled();assert.equal(await label('Nhà cung cấp').inputValue(),id);
  for(const warehouse of ['QA-A · Kho thử A','QA-B · Kho thử B']){
   if(warehouse.startsWith('QA-B'))await go('/Purchases/Create?supplierId='+id);
   await label('Kho nhận').selectOption({label:warehouse});await p.getByRole('combobox',{name:'Sản phẩm dòng 1',exact:true}).selectOption({label:sku+' · Mặt hàng nhập khẩu '+tag});await p.getByRole('spinbutton',{name:'Số lượng dòng 1',exact:true}).fill('10');await p.getByRole('spinbutton',{name:'Đơn giá dòng 1',exact:true}).fill('123456');await button('Lưu đơn nháp').click();await settled();assert.ok(p.url().includes('/Purchases/Details/'));
  }
  await go('/Suppliers/Edit/'+id);await label('Đang hợp tác').uncheck();await button('Lưu nhà cung cấp').click();await settled();assert.equal(await p.getByRole('link',{name:'Lập đơn mua',exact:true}).count(),0);await go('/Purchases/Create');assert.equal(await label('Nhà cung cấp').locator('option[value="'+id+'"]').count(),0);
  let forged=await data();forged.SupplierId=id;forged.WarehouseId=await label('Kho nhận').locator('option').filter({hasText:'QA-A ·'}).getAttribute('value');forged['Lines[0].ProductId']=await p.getByRole('combobox',{name:'Sản phẩm dòng 1',exact:true}).locator('option').filter({hasText:sku+' ·'}).getAttribute('value');forged['Lines[0].Quantity']='10';forged['Lines[0].UnitPrice']='1';r=await p.request.post(base+'/Purchases/Create',{form:forged});assert.match(await body(r),/Chọn nhà cung cấp đang hoạt động/);
  // XLSX export keeps identifiers as text; valid import is atomic, bad/formula files are rejected.
  await go('/Suppliers?search='+code);let downloadPromise=p.waitForEvent('download');await p.getByRole('link',{name:'Xuất Excel',exact:true}).click();let dl=await downloadPromise;await dl.saveAs('suppliers-export.xlsx');
  await go('/Suppliers/Import');await label('File Excel nhà cung cấp').setInputFiles(path.join(fixtures,'valid.xlsx'));await button('Kiểm tra và nhập dữ liệu').click();await settled();assert.match(await p.locator('#main').innerText(),/Đã nhập 2 nhà cung cấp/);
  for(const file of ['invalid.xlsx','formula.xlsx']){await go('/Suppliers/Import');await label('File Excel nhà cung cấp').setInputFiles(path.join(fixtures,file));await button('Kiểm tra và nhập dữ liệu').click();await settled();assert.ok(await p.locator('.validation-summary-errors').count());}
  await go('/Suppliers?search='+encodeURIComponent('Dòng phải rollback '+tag));assert.equal(await p.locator('tbody tr').count(),0);
  await go(detail+'?tab=history');assert.equal((await p.request.get(p.url())).status(),200);assert.equal(await p.locator('tbody tr').count(),2);
  // Read-only supplier user is created by the SQL harness with only CatalogRead/PurchaseRead and warehouse A.
  await p.context().clearCookies();await login('supplier-reader');
  assert.equal((await p.request.get(base+'/Suppliers/Edit/'+id)).status(),403);
  assert.equal((await p.request.get(base+'/Suppliers/Item?supplierId='+id+'&kind=bank')).status(),403);
  assert.equal((await p.request.get(base+'/Suppliers/Import')).status(),403);
  await go(detail+'?tab=contacts');assert.ok(!(await p.locator('#main').innerText()).includes('00123456789'));
  await go(detail+'?tab=products');assert.ok(!(await p.locator('#main').innerText()).includes('123.456'));assert.equal(await p.getByRole('columnheader',{name:'Giá mua',exact:true}).count(),0);
  await go(detail+'?tab=history');assert.equal(await p.locator('tbody tr').count(),1);assert.match(await p.locator('tbody').innerText(),/Kho thử A/);assert.ok(!(await p.locator('tbody').innerText()).includes('Kho thử B'));assert.equal(await p.getByRole('columnheader',{name:'Giá trị chứng từ',exact:true}).count(),0);
  await go('/Partners?kind=suppliers');assert.ok(p.url().includes('/Suppliers'));
  assert.deepEqual(errors,[]);
  fs.writeFileSync('supplier-workspace-results.json',JSON.stringify({passed:true,tag,supplierId:id,code,sku,checks:['supplier-profile','contacts-primary','address-bank-leading-zero','stale-version','imported-country-validation','origin-filters','supplier-offer','quick-purchase','inactive-supplier','xlsx-export','xlsx-import-atomic','xlsx-formula-rejection','read-only-authorization','prices-bank-redaction','warehouse-scoped-history']},null,2));
  console.log('PASS supplier workspace '+code+' / '+sku);
 }finally{await b.close();}
})().catch(e=>{console.error(e);process.exitCode=1});





