// Browser bridge for ServiceRolesBrowserTests. See README.md.
const fs = require('node:fs'), path = require('node:path'), assert = require('node:assert/strict');
const root = path.resolve(process.env.TRIPMATE_WEB_ROOT);
const dep = require('node:module').createRequire(path.join(root,'package.json'));
const {chromium} = dep('playwright');
const lines=require('node:readline').createInterface({input:process.stdin})[Symbol.asyncIterator]();
const cfg=JSON.parse(process.argv[2]);
const {category,policy,service,poi,day}=cfg;
const hotel=category==='Hotel',direct=policy==='PayAtVenue';
const prefix=path.join(process.env.TRIPMATE_ROLES_OUTPUT,(cfg.operations?'use-':'')+category+'-'+policy);
let queue=Promise.resolve();
function relay(msg){
  const next=queue.then(async()=>{
    process.stdout.write(JSON.stringify(msg).replace(/[^\x00-\x7f]/g,c=>'\\u'+c.charCodeAt(0).toString(16).padStart(4,'0'))+'\n');
    return JSON.parse((await lines.next()).value);
  });
  queue=next.catch(()=>{});
  return next;
}
async function run() {
  process.chdir(root);
  const bundle = await dep('esbuild').build({
    stdin:{resolveDir:root, loader:'tsx',contents:`
      import {createRoot} from 'react-dom/client';
      import {TravelerServiceRequestsPage} from './src/features/commercial-services/TravelerServiceRequestsPage';
      import {CommercialServiceDetailBooking} from './src/features/commercial-services/CommercialServiceDetailBooking';
      import {StayDetail} from './src/features/stays/TravelerStays';
      import {ProviderStays} from './src/features/stays/ProviderStays';
      import {BookingDecisionOutcomeView} from './src/features/hotel-service-provider/components/w104/BookingDecisionOutcomeView';
      import {ServiceRefundsScreen} from './src/features/admin/service-refunds/ServiceRefundsScreen';
      const {view,id,poi,service,hotel}=window.cfg;
      createRoot(document.getElementById('app')).render(view==='form'?(hotel?<StayDetail poiId={poi}/>:<CommercialServiceDetailBooking serviceId={service}/>):view==='provider'?<BookingDecisionOutcomeView id={String(id)}/>:view==='offers'?<ProviderStays/>:view==='staff'?<ServiceRefundsScreen/>:<TravelerServiceRequestsPage tab={hotel?'stays':'Vehicle'}/>);`},
    bundle:true, write:false, jsx:'automatic', define:{'process.env.NODE_ENV':'"production"'},
    plugins:[{name:'session',setup(b){
      b.onResolve({filter:/^(next\/link|.*\/(useWebSession|navigation|Toast|TravelServicesTabs|authSession|apiBase))$/},a=>({path:a.path,namespace:'test'}));
      b.onLoad({filter:/.*/,namespace:'test'},()=>({loader:'jsx',resolveDir:root,contents:`
        export const useWebSession=()=>({status:'authenticated',context:{userId:1,role:'Traveler'}});
        export const AuthStorage={getContext:()=>({userId:1,role:"Traveler"})};
        export const getApiBase=()=>'/api/v1';
        export const useRouter=()=>({push:()=>{},replace:()=>{},refresh:()=>{}}),useToast=()=>({showToast:()=>{}}),TravelServicesTabs=()=>null;
        export default function Link({href,children}){return <a href={href}>{children}</a>}`}));
    }}],
  });
  const css = await dep('postcss')([dep('@tailwindcss/postcss')({base:root})]).process(fs.readFileSync('app/globals.css','utf8'),{from:path.resolve('app/globals.css')});
  const browser=await chromium.launch({headless:true,executablePath:process.env.UAT_BROWSER});
  let id,step,failed=false;
  const trace=[];
  const log=(...args)=>{trace.push(args.join(' '));fs.writeFileSync(prefix+'.log',trace.join('\n'))};
  const pages={};
  try{
    for(const role of ['traveler','provider','staff']){
      const page=pages[role]=await browser.newPage({viewport:{width:policy==='Full'?390:1366,height:900}});
      page.setDefaultTimeout(15000);
      page.on('pageerror',e=>log('ERROR',e.message));
      page.on('dialog',d=>d.accept('UAT bank transfer declined'));
      await page.route('**/*',async route=>{
        const req=route.request(),u=new URL(req.url());
        if(req.isNavigationRequest())return route.fulfill({contentType:'text/html',body:'<meta charset="utf-8"><div id="app"></div>'});
        if(!u.pathname.startsWith('/api/'))return route.abort();
        let endpoint=u.pathname.replace('/api/provider/stays/inquiries','/api/provider/stay-inquiries').replace('/api/provider/stays/listings','/api/provider/stay-listings').replace(/^\/api\/(provider|admin)\//,'/api/v1/$1/');
        const wrap=u.pathname.startsWith('/api/provider/service-ops')||u.pathname.startsWith('/api/provider/service-booking-requests')||role==='staff';
        let body=req.postData()||'';
        if(role==='staff'&&body&&endpoint.endsWith('/refunds')){const data=JSON.parse(body);endpoint+='/'+data.id+'/review';delete data.id;body=JSON.stringify(data)}
        const reply=await relay({role,method:req.method(),path:endpoint+u.search,body,key:req.headers()['idempotency-key']});
        log(role,req.method(),endpoint,reply.status,reply.status>=400?reply.text.slice(0,200):'');
        const data=reply.text?JSON.parse(reply.text):null;
        if(endpoint==='/api/v1/traveler/service-booking-requests'&&req.method()==='POST')id=data.id;
        if(endpoint.endsWith('/accept'))id=data.id||data.bookingId;
        return route.fulfill({status:reply.status,json:wrap&&reply.status===200?{success:true,data}:data}).catch(()=>{});
      });
    }
    let page;
    const open=async(role,view)=>{
      step=role+'-'+view;page=pages[role];await page.goto('http://localhost/uat');
      await page.evaluate(data=>window.cfg=data,{view,id,poi,service,hotel});
      await page.addStyleTag({content:css.css+' body{font-family:Arial,sans-serif} .material-symbols-outlined{font-size:0!important}'});
      await page.addScriptTag({content:bundle.outputFiles[0].text});
    };
    const click=name=>page.getByRole('button',{name,exact:typeof name==='string'}).first().click();
    const check=async(name,label)=>{
      await page.getByText(name).first().waitFor();
      if(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth))log('OVERFLOW',label);
      await page.screenshot({path:prefix+'-'+label+'.png',fullPage:true});log('PASS',label)
    };
    const post=async(pattern,fn)=>{
      const [resp]=await Promise.all([page.waitForResponse(r=>r.request().method()==='POST'&&r.url().includes(pattern)),fn()]);
      assert(resp.ok(),await resp.text());await resp.finished();
    };
    await open('traveler','form');
    if(hotel){
      const end=new Date(Date.parse(day)+172800000).toISOString().slice(0,10);
      await page.fill('#stay-arrival',day);await page.fill('#stay-departure',end);
      await page.fill('#stay-contact-name','Mai UAT');await page.fill('#stay-contact','0905123456');
      await post('/stay-inquiries',()=>page.locator('button[type=submit]').last().click());
      await open('provider','offers');await click(/Soạn báo giá/);
      await page.locator('[id^=offer-room-]').first().selectOption(String(service));
      await page.locator('[id^=offer-price-]').first().fill('800000');
      await post('/offers',()=>click(/Gửi báo giá/));
      await open('traveler','requests');await click('Chấp nhận báo giá');
      await post('/accept',()=>click('Chấp nhận'));
    }else{
      await page.getByRole('radiogroup',{name:'Ngày nhận xe'}).getByRole('radio').last().click();
      await page.getByRole('radio',{name:/12:00/}).first().click();
      if(policy==='Deposit')await check(/trả trước 30% qua payOS/,'legacy-terms');
      await page.fill('#contact-name','Mai UAT');await page.fill('#contact-phone','0905123456');await page.fill('#contact-email','mai@example.test');
      await post('/service-booking-requests',()=>page.locator('button[type=submit]').last().click());
      await open('provider','provider');await check(/Xác nhận tiếp nhận/,'provider-before');
      await click(/Xác nhận tiếp nhận/);await post('/decision',()=>click(/Xác nhận đồng ý/));
    }
    assert(id);if(!hotel)await open('traveler','requests');
    if(!direct){
      await check(/Giữ chỗ chờ thanh toán/,'waiting');await post('/'+id+'/payments/mock-complete',()=>click(/Thanh toán ngay/));
      await open('traveler','requests');
    }
    if(cfg.operations)await page.locator('[data-use="'+id+'"]').waitFor();
    await check(/^Phiếu xác nhận dịch vụ$/,'confirmed');
    const slip=page.locator('.tm-confirmation-slip').first();
    const price=hotel?800000:200000;
    const paid=direct?0:policy==='Full'?price:price*0.3;
    const fmt=n=>n.toLocaleString('vi-VN');
    const balance=await slip.getByText('Còn trả tại chỗ').evaluate(el=>el.nextElementSibling.textContent);
    assert(balance.includes(fmt(price-paid)),balance);
    if(!hotel){
      assert((await slip.innerText()).includes('500.000'));
      const pickup=await slip.getByText('Cần chuẩn bị khi nhận xe').evaluate(el=>el.nextElementSibling.textContent);
      assert(pickup.includes(fmt(price-paid+500000)));log('PICKUP',pickup)
    }
    if(direct)assert.equal(await page.getByRole('button',{name:/Thanh toán ngay/}).count(),0);
    log('BALANCE',price,paid,balance);
    if(cfg.operations){
      const path='/api/v1/provider/service-ops/'+id;
      const getOps=async()=>JSON.parse((await relay({role:'provider',path,method:'GET',body:''})).text)[0];
      const original=await getOps();
      const denied=async(role,url,expected,change)=>{
        const res=await relay({role,path:url,method:'POST',body:JSON.stringify(change)});
        assert.equal(res.status,expected,res.text);log('PASS rejected',change.action,role,expected)
      };
      const startChange={action:'start',version:original.version,note:'Biên bản thử',amount:price-paid+(hotel?0:500000)};
      await denied('provider',path,400,startChange);
      await denied('traveler',path,403,startChange);
      await denied('traveler',path.replace('provider','traveler'),400,startChange);
      const act=async(role,a,note,amount)=>{
        await open(role,role==='traveler'?'requests':role);
        const card=page.locator('[data-use="'+id+'"]');
        await card.locator('[data-action="'+a+'"]').click();
        if(note)await card.locator('textarea').fill(note);
        if(amount!==undefined)await card.locator('input').fill(String(amount));
        await post('/service-ops/',()=>card.locator('[data-save]').click());
        log('PASS',a,role,amount??'')
      };
      if(!hotel){
        await act('traveler','request','12 đường UAT, quận 1');
        if(direct)await act('provider','decline','Ngoài vùng phục vụ');
        else await act('provider','deliver');
      }
      await relay({role:'provider',path:'/api/v1/test-arrival',id:Number(id)});
      await denied('provider',path,409,startChange);
      await denied('provider',path,400,{...startChange,version:(await getOps()).version,amount:startChange.amount+1});
      await act('provider','start',hotel?'Phòng 101, đủ tiện nghi, phiếu 021':'59-UAT 123, 500 km, đầy xăng, phiếu 021',price-paid+(hotel?0:500000));
      if(direct){
        await act('traveler','dispute','Cần kiểm tra lại số tiền thu');
        await act('staff','verify','Đã đối chiếu biên nhận có chữ ký');
      }else await act('traveler','receive');
      const damage=!hotel&&policy!=='Full';
      await denied('provider',path,400,{action:'finish',version:(await getOps()).version,note:'Thử khấu trừ vượt mức',amount:500001});
      await act('provider','finish',damage?'Trầy gương trái, ảnh đối chiếu số 001':'Đủ vật dụng, không tổn thất',hotel?undefined:damage?100000:0);
      if(damage){
        await act('traveler','dispute','Gương đã có vết trầy trước đó');
        await act('staff','assess','Biên bản hai bên đồng ý chia đôi',50000);
      }else await act('traveler','agree');
      if(!hotel){
        const back=damage?450000:500000;
        await act('provider','repay','SEC-001',back);
        if(direct){
          await act('traveler','dispute','Chưa nhận lại tiền đảm bảo');
          await act('staff','retry','Giao dịch thất bại theo sao kê');
          await act('provider','repay','SEC-002',back);
        }
        await act('traveler','received');
      }
      await act('traveler','complain','Thời gian chờ nhận dịch vụ quá lâu');
      await open('staff','staff');await check(/Thời gian chờ nhận/,'quality');
      await act('staff','resolve','Đã xác minh và thống nhất biện pháp với khách');
      for(const r of ['traveler','provider']){
        await open(r,r==='traveler'?'requests':r);await check(/Đã xử lý phản ánh/,'closed-'+r);
      }
      log('SUCCESS');return;
    }
    if(policy==='Full'){
      await open('provider','provider');await click(/Hủy yêu cầu này/);
      await page.fill('#w104-cancel-reason','UAT - nhà cung cấp tạm ngừng phục vụ');
      await post('/cancel',()=>click(/Xác nhận hủy/));await open('traveler','requests');
      await check(/tạm ngừng phục vụ/,'reason');
    }else{
      await click('Hủy đặt chỗ');await post('/cancel',()=>click('Xác nhận hủy'));
    }
    if(direct){
      await check(/Đã hủy bởi/,'direct');assert.equal(await page.getByText(/Đang chờ đối tác chuyển tiền/).count(),0);
      await open('staff','staff');await check(/Không có khoản hoàn/,'no-refund');
    }else{
      await check(/Đang chờ đối tác chuyển tiền/,'cancelled');
      const report=async ref=>{
        await open('provider','provider');await page.fill('#w104-refund-reference',ref);
        await post('/refund-confirmation',()=>click(/Xác nhận đã hoàn tiền/));
        await check(/Chờ xác nhận nhận tiền/,'reported-'+ref);
      };
      await report('FT-01');await open('traveler','requests');await check(/FT-01/,'transfer');
      await post('/refund-review',()=>click(/Báo chưa nhận đủ/));await check(/Đã yêu cầu đối soát/,'dispute');
      await open('staff','staff');await check(/Khách báo chưa nhận đủ/,'staff');
      await post('/refunds',()=>click(policy==='Full'?'Đã xác minh tiền đến':'Chuyển thất bại'));
      if(policy!=='Full'){
        await report('FT-02');await open('traveler','requests');await check(/FT-02/,'retry');
        await post('/refund-review',()=>click(/^Đã nhận/));
      }else await open('traveler','requests');
      await check(/^Đã hoàn /,'received');await open('staff','staff');await check(/Không có khoản hoàn/,'closed');
    }
    log('SUCCESS');
  }catch(e){
    const page=pages[step?.split('-')[0]];
    log('FAILED',step,e.message,page?(await page.locator('body').innerText().catch(()=>'')).slice(-1100):'');
    console.error(trace.slice(-5).join('\n'));process.exitCode=1
  }finally{await browser.close();process.stdin.destroy()}
}
run().catch(e=>{console.error(e);process.exit(1)});
