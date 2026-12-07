const { app, BrowserWindow, BrowserView, ipcMain, session } = require('electron');
const path = require('path');
let win, accounts = [], active = null;
const chromeUA = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.0.0 Safari/537.36';
const bubbleTranslator = String.raw`
(() => {
  if (window.__waTranslatorInstalled) return;
  window.__waTranslatorInstalled = true;
  const seen = new WeakSet();
  const lang = s => /[\u4e00-\u9fff]/.test(s) ? 'zh-CN' : 'en';
  async function scan() {
    const bubbles = document.querySelectorAll('[data-testid="msg-container"], .message-in, .message-out');
    for (const bubble of bubbles) {
      if (seen.has(bubble)) continue;
      const textNode = bubble.querySelector('[data-testid="selectable-text"], .selectable-text, span.selectable-text');
      if (!textNode) continue;
      const original = (textNode.innerText || textNode.textContent || '').trim();
      if (!original || original.length < 2 || original.length > 1500) continue;
      seen.add(bubble);
      const from = lang(original), to = from === 'zh-CN' ? 'en' : 'zh-CN';
      try {
        const translated = await window.waApp.translate(original, from, to);
        if (!translated || translated === original || translated.includes('暂时无法')) continue;
        const line = document.createElement('div');
        line.textContent = translated;
        line.setAttribute('data-wa-translated','1');
        line.style.cssText = 'margin-top:5px;padding-top:4px;border-top:1px solid #8bb8a044;color:#087e65;font-size:12px;line-height:1.45;white-space:pre-wrap;user-select:text;';
        textNode.parentElement.appendChild(line);
      } catch(e) {}
    }
  }
  const start = () => { scan(); new MutationObserver(() => scan()).observe(document.body,{childList:true,subtree:true}); };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded',start,{once:true}); else start();
})();
`;
function createWindow(){
  win = new BrowserWindow({width:1440,height:900,minWidth:1050,minHeight:700,backgroundColor:'#f5f7f8',webPreferences:{preload:path.join(__dirname,'preload.js'),contextIsolation:true,nodeIntegration:false}});
  win.loadFile(path.join(__dirname,'index.html'));
  win.on('resize',()=>{if(active)layoutActive();});
}
function layoutActive(){
  if(!active || !win) return;
  const b=win.getContentBounds();
  active.view.setBounds({x:340,y:72,width:Math.max(400,b.width-340),height:Math.max(400,b.height-72)});
}
function showAccount(id){
  const a=accounts.find(x=>x.id===id); if(!a)return;
  if(active && active!==a) win.removeBrowserView(active.view);
  active=a; win.setBrowserView(a.view); layoutActive();
}
ipcMain.handle('account:add',(_,label)=>{
  const id='wa-'+Date.now()+'-'+Math.random().toString(36).slice(2,7);
  const ses=session.fromPartition('persist:'+id);
  const view=new BrowserView({webPreferences:{session:ses,preload:path.join(__dirname,'preload.js'),contextIsolation:true,nodeIntegration:false}});
  view.webContents.setUserAgent(chromeUA);
  view.webContents.on('did-finish-load',()=>{view.webContents.executeJavaScript(bubbleTranslator).catch(()=>{});});
  view.webContents.loadURL('https://web.whatsapp.com');
  accounts.push({id,label:label||'WhatsApp '+(accounts.length+1),view}); showAccount(id);
  return accounts.map(({id,label})=>({id,label}));
});
ipcMain.handle('account:list',()=>accounts.map(({id,label})=>({id,label})));
ipcMain.handle('account:select',(_,id)=>{showAccount(id);return true;});
ipcMain.handle('translate',async(_,text,from,to)=>{
  const source=from||'en', target=to||'zh-CN';
  try {
    const q=new URLSearchParams({client:'gtx',sl:source,tl:target,dt:'t',q:text});
    const r=await fetch('https://translate.googleapis.com/translate_a/single?'+q.toString(),{headers:{'User-Agent':chromeUA}});
    if(!r.ok) throw new Error('Translation request failed: '+r.status);
    const data=await r.json();
    const translated=(data?.[0]||[]).map(part=>part?.[0]||'').join('').trim();
    return translated || '暂时无法翻译';
  } catch(e) { return '翻译服务暂时不可用'; }
});
app.whenReady().then(createWindow);
app.on('window-all-closed',()=>{if(process.platform!=='darwin')app.quit();});
app.on('activate',()=>{if(BrowserWindow.getAllWindows().length===0)createWindow();});
