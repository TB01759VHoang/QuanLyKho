const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
const {chromium}=require(path.resolve(process.argv[2]));
const axePath=process.argv[3]&&path.resolve(process.argv[3]);
const base=process.env.QLK_DEPARTMENT_TEST_URL||'http://127.0.0.1:51886';
if(!/^http:\/\/(127\.0\.0\.1|localhost):\d+$/.test(base))throw new Error('Use a local QA preview with DemoQuickLogin enabled.');
const out=path.resolve('output/department-request-review-ui');fs.mkdirSync(out,{recursive:true});
const evidence={checks:[],layouts:[],axe:[],api:[],pageErrors:[]};let browser,employee;
function check(name,ok,detail){evidence.checks.push({name,passed:Boolean(ok),detail});assert.ok(ok,name+': '+JSON.stringify(detail));}
async function scan(page,name){
 for(const [width,height]of [[1440,1000],[375,900],[320,800],[768,1024]]){
  await page.setViewportSize({width,height});await page.evaluate(()=>scrollTo(0,0));await page.waitForTimeout(100);
  const overflow=await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth+1);
  evidence.layouts.push({name,width,height,overflow});check(name+' no page overflow '+width,!overflow);
  const clipped=await page.locator('[data-request-shortage]').evaluateAll(nodes=>nodes.filter(n=>n.textContent&&n.scrollWidth>n.clientWidth+1).map(n=>({text:n.textContent,width:n.clientWidth,scrollWidth:n.scrollWidth,whiteSpace:getComputedStyle(n).whiteSpace})));
  check(name+' warning text not clipped '+width,clipped.length===0,clipped);
  if(axePath&&[1440,375].includes(width)){
   await page.addScriptTag({path:axePath});
   const violations=await page.evaluate(async()=>{const r=await axe.run(document,{runOnly:{type:'tag',values:['wcag2a','wcag2aa','wcag21a','wcag21aa','wcag22aa','best-practice']}});return r.violations.map(v=>({id:v.id,nodes:v.nodes.map(n=>n.target)}));});
   evidence.axe.push({name,width,violations});check(name+' axe '+width,violations.length===0,violations);
   await page.screenshot({path:path.join(out,name+'-'+width+'.png'),fullPage:true});
  }
 }
}
async function login(name){
 const page=await browser.newPage({viewport:{width:375,height:900}});page.setDefaultTimeout(12000);
 page.on('pageerror',e=>evidence.pageErrors.push(e.message));
 await page.goto(base+'/Account/Login');
 const response=await page.request.get(base+'/DemoAccounts',{maxRedirects:0});
 assert.match(response.headers()['x-qlk-isolated-run']||'',/^[a-f0-9]{32}$/, 'Use a fresh preview from New-UpgradeQa.ps1');
 const directory=await response.json();const account=directory.find(a=>a.userName===name);
 assert.ok(account,'QA account '+name);await page.locator('[data-demo-open]').click();await page.locator('#demo-account-search').fill(name);
 await page.locator(`[data-demo-list] button[data-account-id="${account.id}"]`).click();
 await Promise.all([page.waitForURL(u=>!u.pathname.includes('/Account/Login')),page.locator('[data-demo-login]').click()]);
 return page;
}
(async()=>{
 browser=await chromium.launch({channel:'msedge',headless:true});
 employee=await login('linh.ketoan');const head=await login('huyen.ketoan');
 employee.on('response',async response=>{
  if(response.url().includes('/DepartmentRequests/CheckShortages')&&response.status()===200){try{evidence.api.push(await response.json());}catch{}}
 });
 await employee.goto(base+'/DepartmentRequests/Create');
 await employee.locator('[name="WarehouseId"]').selectOption('1');
 const choices=await employee.locator('#product-0 option[data-unit]').evaluateAll(nodes=>nodes.map(n=>({id:n.value,unit:n.dataset.unit})));
 const first=choices[0],other=choices.find(o=>o.unit!==first.unit)||choices[1];
 await employee.locator('#product-0').selectOption(first.id);await employee.locator('#qty-0').fill('1000000');
 await employee.locator('[name="Purpose"]').fill('QA kiểm tra điều chỉnh yêu cầu '+Date.now());
 await employee.locator('#shortage-0').getByText('Kho chưa đủ hàng',{exact:false}).waitFor();
 check('unit follows product selection',await employee.locator('[data-request-unit]').first().textContent()===first.unit);
 await employee.locator('#add-request-line').click();
 await employee.locator('#product-3').selectOption(other.id);
 check('new row unit and binding',await employee.locator('#request-lines tr').nth(3).locator('[data-request-unit]').textContent()===other.unit&&await employee.locator('#qty-3').getAttribute('name')==='Lines[3].Quantity');
 check('new row warning described by unique ID',await employee.locator('#qty-3').getAttribute('aria-describedby')==='shortage-3');
 await employee.locator('#product-3').selectOption('0');
 await scan(employee,'create-shortage');
 check('API never sends stock fields',evidence.api.length>0&&evidence.api.every(r=>Object.keys(r).join(',')==='shortageProductIds'),evidence.api);
 check('requester has no inventory access',(await employee.request.get(base+'/Inventory',{maxRedirects:0})).headers().location?.includes('Denied'));
 await Promise.all([employee.waitForURL(/DepartmentRequests\/Details\//),employee.getByRole('button',{name:'Gửi trưởng phòng duyệt',exact:true}).click()]);
 const details=employee.url();evidence.requestUrl=details;
 check('server renders shortage after submit',(await employee.locator('main').innerText()).includes('Kho hiện chưa đủ hàng'));
 await head.goto(details);await scan(head,'head-review');
 await head.locator('#revision-note').fill('Điều chỉnh số lượng còn 5 theo nhu cầu thực tế');
 await Promise.all([head.waitForResponse(r=>r.request().method()==='POST'&&r.url().includes('/Transition/')),head.getByRole('button',{name:'Yêu cầu chỉnh sửa',exact:true}).click()]);
 await head.waitForLoadState('networkidle');
 await employee.goto(details);
 check('requester sees reason',(await employee.locator('main').innerText()).includes('Điều chỉnh số lượng còn 5'));
 await employee.getByRole('link',{name:'Chỉnh sửa yêu cầu',exact:true}).click();
 check('edit retains selected product',await employee.locator('#product-0').inputValue()===first.id);
 await employee.locator('#qty-0').fill('5');await scan(employee,'edit-request');
 await Promise.all([employee.waitForURL(details),employee.getByRole('button',{name:'Gửi trưởng phòng duyệt',exact:true}).click()]);
 await head.goto(details);
 check('revised quantity goes back to review',await head.locator('[data-request-status]').getAttribute('data-request-status')==='SUBMITTED'&&(await head.locator('main table tbody tr').first().locator('td').nth(1).textContent()).trim()==='5');
 await head.locator('#cancel-note').fill('QA: kết thúc kiểm tra, không cấp hàng');
 head.once('dialog',dialog=>dialog.accept());
 await Promise.all([head.waitForResponse(r=>r.request().method()==='POST'&&r.url().includes('/Transition/')),head.getByRole('button',{name:'Hủy yêu cầu',exact:true}).click()]);
 await head.waitForLoadState('networkidle');
 await employee.goto(details);
 check('head can cancel and requester sees status',await employee.locator('[data-request-status]').getAttribute('data-request-status')==='CANCELLED');
 check('history retains revision and cancellation',(await employee.locator('main').innerText()).includes('Trưởng phòng hủy yêu cầu: QA: kết thúc kiểm tra'));
 await scan(employee,'cancelled-request');
 check('no runtime JavaScript errors',evidence.pageErrors.length===0,evidence.pageErrors);
 await browser.close();fs.writeFileSync(path.join(out,'results.json'),JSON.stringify(evidence,null,2));
 console.log(JSON.stringify({checks:evidence.checks.length,layouts:evidence.layouts.length,axeScans:evidence.axe.length,requestUrl:details}));
})().catch(async e=>{
 evidence.error=e.stack;
 if(employee){evidence.failureState={url:employee.url(),text:await employee.locator('main').innerText(),invalid:await employee.locator('form :invalid').evaluateAll(es=>es.map(e=>({name:e.name,message:e.validationMessage,value:e.value})))};await employee.screenshot({path:path.join(out,'failure.png'),fullPage:true});}
 fs.writeFileSync(path.join(out,'results.json'),JSON.stringify(evidence,null,2));console.error(e);await browser?.close();process.exitCode=1;
});
