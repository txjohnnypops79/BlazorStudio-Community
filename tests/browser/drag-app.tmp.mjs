import { chromium } from '@playwright/test'; import { spawn, execSync } from 'node:child_process';
const S='C:/Users/infam/AppData/Local/Temp/claude/s/180646042899/scratchpad/',repo='C:/Dev/BlazorFormStudio';
const old=execSync('git show master:src/BlazorStudio.Core/wwwroot/native-razor-designer.js',{cwd:repo}).toString();
const url='http://127.0.0.1:5391';
const host=spawn('dotnet',[repo+'/src/BlazorStudio.Web/bin/Debug/net10.0/BlazorStudio.Web.dll','--urls',url,'--contentRoot',repo+'/src/BlazorStudio.Web'],{cwd:repo,windowsHide:true,stdio:'ignore',env:{...process.env,ASPNETCORE_ENVIRONMENT:'Development',LOCALAPPDATA:S.replaceAll('/','\\')+'appdata'}});
let b;try{for(let i=0;i<100;i++){try{if((await fetch(url)).ok)break}catch{}await new Promise(r=>setTimeout(r,150));}
b=await chromium.launch({channel:'msedge',headless:true});
for(const mode of ['old','new']){const p=await b.newPage({viewport:{width:1500,height:950}});
 if(mode==='old')await p.route(/native-razor-designer.*\.js/,r=>r.fulfill({contentType:'text/javascript',body:old}));
 await p.goto(url);await p.waitForSelector('.st-root');
 await p.getByText('Open a project or solution').first().click();
 await p.locator('#studio-open-path').fill(S.replaceAll('/','\\')+'IMcopy\\IM.Client\\IM.Client.csproj');await p.keyboard.press('Enter');
 await p.waitForTimeout(500);const go=p.getByRole('button',{name:'Open',exact:true});if(await go.count())await go.first().click().catch(()=>{});
 const ex=p.locator('.ws-explorer');await ex.waitFor().catch(async e=>{await p.screenshot({path:S+'fail.png'});console.log((await p.locator('body').innerText()).slice(0,1200));throw e});
 for(const n of ['Pages','Inventory']){const x=ex.getByRole('button',{name:n,exact:true});if(!await ex.getByText('InventoryList.razor',{exact:true}).count())await x.first().click();await p.waitForTimeout(400);}
 await ex.getByRole('button',{name:'InventoryList.razor',exact:true}).first().click();
 const f=p.frameLocator('iframe[title="Editable static Razor source"]');const h=f.locator('h1').first();await h.waitFor({timeout:40000});await p.waitForTimeout(1500);
 const cdp=await p.context().newCDPSession(p);await cdp.send('Emulation.setCPUThrottlingRate',{rate:2});
 const res=[];
 for(const sel of ['h1','.ws-header-actions button >> nth=0','h1','.ws-header-actions button >> nth=1','h1']){
  const el=f.locator(sel).first();const box=await el.boundingBox();const x=box.x+15,y=box.y+box.height/2;await p.mouse.move(x,y);
  await p.evaluate(()=>{window.fr=[];window.on=true;let l=performance.now();const t=n=>{fr.push(n-l);l=n;on&&requestAnimationFrame(t)};requestAnimationFrame(t)});
  const t=Date.now();await p.mouse.down();let ghost=0;
  for(let i=1;i<=40;i++){await p.mouse.move(x+i*4,y+i*3);if(!ghost&&await f.locator('.native-drag-ghost').count())ghost=Date.now()-t;}
  const gaps=await p.evaluate(()=>{on=false;return fr.slice(1)});
  if(sel==='h1'&&res.length===0)await p.screenshot({path:S+'app-'+mode+'.png'});
  await p.keyboard.up('Shift');await p.mouse.move(x,y);await p.mouse.up();await p.waitForTimeout(700);
  res.push(sel.slice(-8)+': longest frame '+Math.max(...gaps).toFixed(0)+'ms, frames>20ms '+gaps.filter(g=>g>20).length+'/'+gaps.length+', ghost '+ghost+'ms');}
 const count=await p.locator('.native-selection-count').textContent();
 const crumb=await p.locator('.native-breadcrumbs button[aria-current=location]').textContent();
 console.log(mode,res.join('\n   '),'\n  ',count,crumb);await p.close();}
}finally{await b?.close();host.kill();}
