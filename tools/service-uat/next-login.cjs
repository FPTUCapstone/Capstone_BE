const fs=require('fs'),path=require('path');
const dep=require('node:module').createRequire(path.resolve(process.env.TRIPMATE_WEB_ROOT,'package.json'));
const origin='http://127.0.0.1:3317', dir=path.resolve(process.env.TRIPMATE_NEXT_FIXTURE);
const wait=ms=>new Promise(r=>setTimeout(r,ms));
async function command(action,id,day=''){
 const tag=Date.now()+'-'+process.pid;
 for(let j=0;;j++){try{fs.mkdirSync(dir+'/writing');break}catch(e){if(j>300)throw e;await wait(100)}}
 try{
 fs.writeFileSync(dir+'/temp',[action,id,day,tag].join(','));
 fs.renameSync(dir+'/temp',dir+'/request');
 for(let i=0;i<400;i++){
   await wait(150);
   if(fs.existsSync(dir+'/ack')&&fs.readFileSync(dir+'/ack','utf8')===tag)return action==='check'?JSON.parse(fs.readFileSync(dir+'/result','utf8'))
     :(fs.existsSync(dir+'/reply')?fs.readFileSync(dir+'/reply','utf8'):'')||true;
 }
 throw Error('Fixture timeout');
 }finally{fs.rmdirSync(dir+'/writing')}
}
async function login(browser,category,role,log){
 const page=await browser.newPage({viewport:{width:1360,height:900},locale:'vi-VN',timezoneId:'Asia/Ho_Chi_Minh'});
 page.setDefaultTimeout(45000);
 page.on('pageerror',e=>log('ERROR',role,e.message.slice(0,160)));
 page.on('dialog',d=>d.accept('Căn cứ UAT đã xác minh'));
 page.on('response',r=>{const u=new URL(r.url());if(u.origin===origin&&(r.status()>=400||r.request().method()==='POST'))log(role,r.request().method(),u.pathname,r.status())});
 const admin=role.startsWith('staff');
 const start=admin?'/admin/login':'/sign-in';
 // staff, staff2; traveler; provider; providerB (the other provider account of the same category).
 const email=role==='staff2'?'staff-refunds-2@example.test':admin?'staff-refunds@example.test'
   :role==='providerB'?category.toLowerCase()+'-legacy-listing-provider@example.test':category.toLowerCase()+'-'+role+'-request@example.test';
 for(let attempt=1;;attempt++) try {
 // Wait for hydration: a form submitted before React attaches posts natively to the page (dev server compiles lazily).
 await page.goto(origin+start,{waitUntil:'networkidle',timeout:120000}).catch(()=>{});
 await page.locator('input[type=email],input[name=email]').first().waitFor();
 await page.waitForTimeout(1500);
 await page.locator('input[type=email],input[name=email]').first().fill(email);
 await page.locator('input[type=password]').first().fill(process.env.NEXT_UAT_PASSWORD);
 await page.locator('form button[type=submit]').first().click();
 await page.waitForURL(u=>u.pathname!==start,{timeout:45000,waitUntil:'commit'});
 log('LOGIN',role,new URL(page.url()).pathname);return page;
 }catch(e){log('LOGIN FAILED',role,attempt,(await page.locator('body').innerText().catch(()=>'')).slice(-300));if(attempt>=3)throw e}
}
module.exports={login,origin,dir,command,dep};
if(require.main===module)(async()=>{const b=await dep('playwright').chromium.launch({executablePath:process.env.UAT_BROWSER});try{await Promise.allSettled(['traveler','provider','staff'].map(r=>login(b,'Vehicle',r,console.log).catch(e=>console.log(e.message.slice(0,200)))))}finally{await b.close()}})();
