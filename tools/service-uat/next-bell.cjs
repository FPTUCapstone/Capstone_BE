const {login,origin,dir,dep}=require('./next-login.cjs');
const assert=require('node:assert/strict');
(async()=>{
  const browser=await dep('playwright').chromium.launch({executablePath:process.env.UAT_BROWSER});
  try{
    for(const category of (process.argv[2]?[process.argv[2]]:['Vehicle','Hotel','Restaurant'])){
      const p=await login(browser,category,'traveler',console.log);
      await p.goto(origin+'/services/requests?tab='+(category==='Hotel'?'stays':category),{waitUntil:'domcontentloaded'});
      await p.getByRole('button',{name:'Thông báo',exact:true}).first().click();
      const msg=p.locator('li button[aria-label]').filter({hasText:/SR-\d+/}).first();
      await msg.waitFor({timeout:16000});
      const id=(await msg.innerText()).match(/SR-(\d+)/)[1];
      await msg.click();
      await p.waitForURL(u=>u.searchParams.get('booking')===id);
      const card=p.locator('#service-booking-'+id+'[aria-current=true]');
      await card.waitFor();
      if(category!=='Hotel')assert.equal(new URL(p.url()).searchParams.get('tab'),category);
      await p.screenshot({path:dir+'/'+category+'-notification.png'});
      console.log('BELL PASS',category,id,p.url());
      const otherCategory=category==='Vehicle'?'Hotel':'Vehicle';
      const other=Number(require('fs').readFileSync(dir+'/'+otherCategory+'-0.log','utf8').match(/SUCCESS (\d+) Completed/)[1]);
      await p.goto(origin+'/services/requests?booking='+other,{waitUntil:'domcontentloaded'});
      await p.getByText('Không tìm thấy yêu cầu #'+other,{exact:false}).first().waitFor();
      assert.equal(await p.locator('#service-booking-'+other).count(),0);
      console.log('PRIVATE PASS',category);
      await p.close();
    }
  }finally{await browser.close()}
})().catch(e=>{console.error(e.message.slice(0,350));process.exitCode=1});
