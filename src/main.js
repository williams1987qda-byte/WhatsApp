const { app, BrowserWindow, BrowserView, ipcMain, session } = require('electron');
const path = require('path');
let win, accounts = [], active = null;
function createWindow(){
  win = new BrowserWindow({width:1440,height:900,minWidth:1050,minHeight:700,backgroundColor:'#f5f7f8',webPreferences:{preload:path.join(__dirname,'preload.js'),contextIsolation:true,nodeIntegration:false}});
  win.loadFile(path.join(__dirname,'index.html'));
}
function showAccount(id){
  const a=accounts.find(x=>x.id===id); if(!a)return;
  if(active){win.removeBrowserView(active.view);}
  active=a; win.setBrowserView(a.view);
  a.view.setBounds({x:340,y:72,width:win.getContentBounds().width-340,height:win.getContentBounds().height-72});
  a.view.setAutoResize({width:true,height:true});
}
ipcMain.handle('account:add',(_,label)=>{const id='wa-'+Date.now()+'-'+Math.random().toString(36).slice(2,7);const ses=session.fromPartition('persist:'+id);const view=new BrowserView({webPreferences:{session:ses,contextIsolation:true,nodeIntegration:false}});view.webContents.loadURL('https://web.whatsapp.com');accounts.push({id,label:label||'WhatsApp '+(accounts.length+1),view});showAccount(id);return accounts.map(({id,label})=>({id,label}));});
ipcMain.handle('account:list',()=>accounts.map(({id,label})=>({id,label})));
ipcMain.handle('account:select',(_,id)=>{showAccount(id);return true;});
ipcMain.handle('translate',async(_,text,from,to)=>{const q=new URLSearchParams({q:text,langpair:(from||'en')+'|'+(to||'zh-CN')});try{const r=await fetch('https://api.mymemory.translated.net/get?'+q);const j=await r.json();return j.responseData?.translatedText||'暂时无法翻译';}catch(e){return '翻译服务暂时不可用';}});
app.whenReady().then(createWindow);
app.on('window-all-closed',()=>{if(process.platform!=='darwin')app.quit();});
app.on('activate',()=>{if(BrowserWindow.getAllWindows().length===0)createWindow();});
win?.on('resize',()=>{if(active)showAccount(active.id);});
