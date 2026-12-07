const { app, BrowserWindow, BrowserView, ipcMain, session } = require('electron');
const path = require('path');
let win, accounts = [], active = null;
const chromeUA = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.0.0 Safari/537.36';
const bubbleTranslator = String.raw`
(() => {
  if (window.__waTranslatorInstalled) return;
  window.__waTranslatorInstalled = true;
  const seen = new WeakSet();
  const lang = s => /[\\u4e00-\\u9fff]/.test(s) ? 'zh-CN' : 'en';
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
  function mountComposerTranslator() {
    if (document.getElementById('wa-composer-translator')) return;
    const footer = document.querySelector('footer');
    if (!footer || !footer.parentElement) return;
    const panel = document.createElement('section');
    panel.id = 'wa-composer-translator';
    panel.innerHTML = '<div class="wa-trans-result" id="wa-trans-result">译文会显示在这里</div><div class="wa-trans-row"><textarea id="wa-trans-source" placeholder="请输入原文，回车翻译为英语，再次回车发送；Shift + Enter 换行"></textarea><button id="wa-trans-go">翻译</button></div><div class="wa-trans-help">原文在下方，译文在上方。</div>';
    const style = document.createElement('style');
    style.textContent = '#wa-composer-translator{position:fixed;z-index:999999;left:8px;right:8px;bottom:8px;background:#fff;border:1px solid #dbe4df;border-radius:9px;padding:8px;box-shadow:0 2px 12px #00000012;font:13px Arial,sans-serif}#wa-composer-translator .wa-trans-result{min-height:22px;color:#087e65;padding:2px 4px 6px;white-space:pre-wrap}#wa-composer-translator .wa-trans-row{display:flex;gap:8px;align-items:stretch}#wa-composer-translator textarea{flex:1;min-height:60px;max-height:100px;resize:vertical;border:1px solid #d8e0dc;border-radius:7px;padding:8px;font:13px Arial,sans-serif}#wa-composer-translator button{border:0;border-radius:7px;background:#25d366;color:#073b2b;padding:0 14px;cursor:pointer;font-weight:600}#wa-composer-translator .wa-trans-help{font-size:11px;color:#718078;margin-top:5px}footer{margin-bottom:116px!important}';
    document.head.appendChild(style);
    footer.parentElement.appendChild(panel);
    const input=panel.querySelector('#wa-trans-source'), result=panel.querySelector('#wa-trans-result');
    async function translateInput(){
      const text=input.value.trim(); if(!text)return;
      const from=lang(text),to=from==='zh-CN'?'en':'zh-CN';
      result.textContent='正在翻译…';
      result.textContent=await window.waApp.translate(text,from,to);
    }
    panel.querySelector('#wa-trans-go').addEventListener('click',translateInput);
    input.addEventListener('keydown',e=>{if(e.key==='Enter'&&!e.shiftKey){e.preventDefault();translateInput();}});
  }
  const start = () => {
    scan(); mountComposerTranslator();
    new MutationObserver(() => { scan(); mountComposerTranslator(); }).observe(document.body,{childList:true,subtree:true});
  };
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
