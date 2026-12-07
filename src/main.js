const { app, BrowserWindow, BrowserView, ipcMain, session } = require('electron');
const path = require('path');
const fs = require('fs');
const crypto = require('crypto');

let win = null;
let accounts = [];
let activeId = null;
let layoutTimer = null;
const accountFile = () => path.join(app.getPath('userData'), 'accounts.json');
const chromeUA = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.0.0 Safari/537.36';

function readSavedAccounts() {
  try {
    const data = JSON.parse(fs.readFileSync(accountFile(), 'utf8'));
    return Array.isArray(data) ? data.filter(x => typeof x.id === 'string' && typeof x.label === 'string') : [];
  } catch { return []; }
}
function saveAccounts() {
  try {
    fs.mkdirSync(path.dirname(accountFile()), { recursive: true });
    const tmp = accountFile() + '.tmp';
    fs.writeFileSync(tmp, JSON.stringify(accounts.map(({id,label}) => ({id,label})), null, 2));
    fs.renameSync(tmp, accountFile());
  } catch (e) { console.error('Could not save account list:', e); }
}

const bubbleTranslator = String.raw`
(() => {
  if (window.__waTranslatorInstalled) return;
  window.__waTranslatorInstalled = true;
  const translated = new WeakSet();
  const pending = new WeakSet();
  const cache = new Map();
  let scanning = false, requested = false;
  const hasChinese = s => /[\\u4e00-\\u9fff]/.test(s);
  const language = s => hasChinese(s) ? 'zh-CN' : 'auto';
  const languages = [
    ['zh-CN','中文（简体）'],['zh-TW','中文（繁體）'],['en','英语'],['es','西班牙语'],
    ['fr','法语'],['de','德语'],['it','意大利语'],['pt','葡萄牙语'],['pt-BR','葡萄牙语（巴西）'],
    ['ja','日语'],['ko','韩语'],['ru','俄语'],['ar','阿拉伯语'],['hi','印地语'],
    ['th','泰语'],['vi','越南语'],['id','印尼语'],['ms','马来语'],['tl','菲律宾语'],
    ['tr','土耳其语'],['nl','荷兰语'],['pl','波兰语'],['uk','乌克兰语'],['sv','瑞典语'],
    ['da','丹麦语'],['no','挪威语'],['fi','芬兰语'],['el','希腊语'],['he','希伯来语'],
    ['cs','捷克语'],['ro','罗马尼亚语'],['hu','匈牙利语'],['bn','孟加拉语'],['fa','波斯语']
  ];
  function selectedTarget() {
    return document.getElementById('wa-target-language')?.value || 'en';
  }
  async function scan() {
    if (scanning) { requested = true; return; }
    scanning = true;
    try {
      const bubbles = document.querySelectorAll('[data-testid="msg-container"], .message-in, .message-out');
      for (const bubble of bubbles) {
        if (translated.has(bubble) || pending.has(bubble)) continue;
        const textNode = bubble.querySelector('[data-testid="selectable-text"], .selectable-text, span.selectable-text');
        if (!textNode) continue;
        const original = (textNode.innerText || textNode.textContent || '').trim();
        if (!original || original.length < 2 || original.length > 1500) continue;
        pending.add(bubble);
        const isChinese = hasChinese(original);
        const from = isChinese ? 'zh-CN' : 'auto';
        const to = isChinese ? selectedTarget() : 'zh-CN';
        if (from === to) { translated.add(bubble); continue; }
        try {
          const key = from + '|' + to + '|' + original;
          let result = cache.get(key);
          if (!result) {
            result = await window.waApp.translate(original, from, to);
            if (result && !result.includes('暂时不可用') && !result.includes('请稍后重试') && !result.includes('暂时无法')) cache.set(key, result);
          }
          if (result && result !== original && bubble.isConnected && !bubble.querySelector('[data-wa-translated="1"]')) {
            const line = document.createElement('div');
            line.textContent = result;
            line.setAttribute('data-wa-translated','1');
            line.style.cssText = 'margin-top:5px;padding-top:4px;border-top:1px solid #8bb8a044;color:#087e65;font-size:12px;line-height:1.45;white-space:pre-wrap;user-select:text;';
            textNode.parentElement.appendChild(line);
            translated.add(bubble);
          }
        } catch (e) { console.warn('Message translation failed', e); }
      }
    } finally {
      scanning = false;
      if (requested) { requested = false; setTimeout(scan, 250); }
    }
  }

  function mountComposerTranslator() {
    if (document.getElementById('wa-composer-translator')) return;
    const footer = document.querySelector('footer');
    if (!footer || !footer.parentElement) return;
    const panel = document.createElement('section');
    panel.id = 'wa-composer-translator';
    panel.innerHTML = '<div class="wa-trans-result" id="wa-trans-result">译文会显示在这里</div><div class="wa-trans-row"><textarea id="wa-trans-source" placeholder="请输入原文，回车翻译；Shift + Enter 换行"></textarea><select id="wa-target-language" title="选择目标语言"></select><button id="wa-trans-go">翻译</button></div><div class="wa-trans-help">外语消息自动译为中文；中文消息可译为所选语言。原文保持不变。</div>';
    const style = document.createElement('style');
    style.textContent = '#wa-composer-translator{position:fixed;z-index:999999;left:8px;right:8px;bottom:8px;background:#fff;border:1px solid #dbe4df;border-radius:9px;padding:8px;box-shadow:0 2px 12px #00000012;font:13px Arial,sans-serif}#wa-composer-translator .wa-trans-result{min-height:22px;color:#087e65;padding:2px 4px 6px;white-space:pre-wrap}#wa-composer-translator .wa-trans-row{display:flex;gap:8px;align-items:stretch}#wa-composer-translator textarea{flex:1;min-width:100px;min-height:60px;max-height:100px;resize:vertical;border:1px solid #d8e0dc;border-radius:7px;padding:8px;font:13px Arial,sans-serif}#wa-composer-translator select{max-width:145px;border:1px solid #d8e0dc;border-radius:7px;padding:5px;background:#fff}#wa-composer-translator button{border:0;border-radius:7px;background:#25d366;color:#073b2b;padding:0 14px;cursor:pointer;font-weight:600}#wa-composer-translator .wa-trans-help{font-size:11px;color:#718078;margin-top:5px}footer{margin-bottom:125px!important}';
    document.head.appendChild(style);
    footer.parentElement.appendChild(panel);
    const input = panel.querySelector('#wa-trans-source');
    const result = panel.querySelector('#wa-trans-result');
    const select = panel.querySelector('#wa-target-language');
    languages.forEach(([code,name]) => { const option=document.createElement('option'); option.value=code; option.textContent=name; if(code==='en') option.selected=true; select.appendChild(option); });
    let translating = false;
    async function translateInput() {
      const text = input.value.trim();
      if (!text || translating) return;
      translating = true;
      const isChinese = hasChinese(text);
      const from = isChinese ? 'zh-CN' : 'auto';
      const to = isChinese ? select.value : 'zh-CN';
      result.textContent = '正在翻译…';
      try { result.textContent = await window.waApp.translate(text, from, to); }
      finally { translating = false; }
    }
    panel.querySelector('#wa-trans-go').addEventListener('click', translateInput);
    input.addEventListener('keydown', e => {
      if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); translateInput(); }
    });
  }
  function start() {
    scan(); mountComposerTranslator();
    const observer = new MutationObserver(() => {
      if (!window.__waScanScheduled) {
        window.__waScanScheduled = true;
        setTimeout(() => { window.__waScanScheduled = false; scan(); mountComposerTranslator(); }, 350);
      }
    });
    observer.observe(document.body, { childList: true, subtree: true });
  }
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start, { once: true });
  else start();
})();
`;

function layoutActive() {
  if (!win || !activeId) return;
  const account = accounts.find(a => a.id === activeId);
  if (!account || account.view.webContents.isDestroyed()) return;
  const b = win.getContentBounds();
  account.view.setBounds({ x: 340, y: 0, width: Math.max(400, b.width - 340), height: Math.max(400, b.height) });
}
function scheduleLayout() {
  if (layoutTimer) clearTimeout(layoutTimer);
  layoutTimer = setTimeout(() => { layoutTimer = null; layoutActive(); }, 80);
}
function createAccountView(record) {
  const ses = session.fromPartition('persist:wa-account-' + record.id);
  const view = new BrowserView({
    webPreferences: {
      session: ses,
      preload: path.join(__dirname, 'preload.js'),
      contextIsolation: true,
      nodeIntegration: false,
      sandbox: true
    }
  });
  view.webContents.setUserAgent(chromeUA);
  view.webContents.on('did-finish-load', () => {
    view.webContents.executeJavaScript(bubbleTranslator).catch(err => console.warn('Translator injection failed:', err));
  });
  view.webContents.on('render-process-gone', () => {
    if (!view.webContents.isDestroyed()) setTimeout(() => {
      if (!view.webContents.isDestroyed()) view.webContents.reload();
    }, 1500);
  });
  view.webContents.on('unresponsive', () => console.warn('WhatsApp Web is temporarily unresponsive'));
  view.webContents.loadURL('https://web.whatsapp.com').catch(err => console.error('WhatsApp Web load failed:', err));
  return view;
}
function showAccount(id) {
  const account = accounts.find(a => a.id === id);
  if (!account || !win) return false;
  if (activeId && activeId !== id) {
    const previous = accounts.find(a => a.id === activeId);
    if (previous) win.removeBrowserView(previous.view);
  }
  activeId = id;
  if (!win.getBrowserViews().includes(account.view)) win.addBrowserView(account.view);
  layoutActive();
  return true;
}
function createWindow() {
  win = new BrowserWindow({
    width: 1440, height: 900, minWidth: 1050, minHeight: 700,
    backgroundColor: '#f5f7f8',
    webPreferences: { preload: path.join(__dirname, 'preload.js'), contextIsolation: true, nodeIntegration: false, sandbox: true }
  });
  win.loadFile(path.join(__dirname, 'index.html'));
  win.on('resize', scheduleLayout);
  win.on('closed', () => { win = null; activeId = null; });
}
ipcMain.handle('account:add', async (_, label) => {
  const id = crypto.randomUUID();
  const record = { id, label: label || 'WhatsApp ' + (accounts.length + 1), view: null };
  record.view = createAccountView(record);
  accounts.push(record);
  saveAccounts();
  showAccount(id);
  return accounts.map(({id,label}) => ({id,label}));
});
ipcMain.handle('account:list', () => accounts.map(({id,label}) => ({id,label})));
ipcMain.handle('account:select', (_, id) => showAccount(id));

const translationCache = new Map();
const activeTranslations = new Map();
ipcMain.handle('translate', async (_, text, from, to) => {
  const value = String(text || '').trim();
  if (!value) return '';
  if (value.length > 4000) return '文本过长，请分段翻译';
  const source = from || 'auto', target = to || 'zh-CN';
  const key = source + '|' + target + '|' + value;
  if (translationCache.has(key)) return translationCache.get(key);
  if (activeTranslations.has(key)) return activeTranslations.get(key);
  const task = (async () => {
    const errors = [];
    // Provider 1: Google Translate public web endpoint.
    try {
      const q = new URLSearchParams({ client: 'gtx', sl: source, tl: target, dt: 't', q: value });
      const response = await fetch('https://translate.googleapis.com/translate_a/single?' + q.toString(), {
        headers: { 'User-Agent': chromeUA, 'Accept': 'application/json,text/plain,*/*' },
        signal: AbortSignal.timeout(15000)
      });
      if (!response.ok) throw new Error('Google Translate HTTP ' + response.status);
      const data = await response.json();
      const result = (data?.[0] || []).map(part => part?.[0] || '').join('').trim();
      if (!result) throw new Error('Google Translate returned empty text');
      // Never present unchanged source text as a successful translation.
      if (result.toLocaleLowerCase() === value.toLocaleLowerCase() && source === 'auto' && target === 'zh-CN') {
        const retryQ = new URLSearchParams({ client: 'gtx', sl: 'en', tl: target, dt: 't', q: value });
        const retryResponse = await fetch('https://translate.googleapis.com/translate_a/single?' + retryQ.toString(), {
          headers: { 'User-Agent': chromeUA, 'Accept': 'application/json,text/plain,*/*' },
          signal: AbortSignal.timeout(15000)
        });
        if (retryResponse.ok) {
          const retryData = await retryResponse.json();
          const retryResult = (retryData?.[0] || []).map(part => part?.[0] || '').join('').trim();
          if (retryResult && retryResult.toLocaleLowerCase() !== value.toLocaleLowerCase()) {
            translationCache.set(key, retryResult);
            return retryResult;
          }
        }
        throw new Error('Detected source was not translated; refusing to show original as translation');
      }
      if (result.toLocaleLowerCase() === value.toLocaleLowerCase()) {
        throw new Error('Translation result is identical to source');
      }
      translationCache.set(key, result);
      if (translationCache.size > 500) translationCache.delete(translationCache.keys().next().value);
      return result;
    } catch (e) { errors.push(String(e?.message || e)); }

    // Provider 2: MyMemory fallback, useful when Google is unavailable.
    try {
      const pair = (source === 'auto' ? 'en' : source) + '|' + target;
      const q = new URLSearchParams({ q: value, langpair: pair });
      const response = await fetch('https://api.mymemory.translated.net/get?' + q.toString(), {
        headers: { 'User-Agent': 'WhatsAppTranslator/1.0', 'Accept': 'application/json' },
        signal: AbortSignal.timeout(15000)
      });
      if (!response.ok) throw new Error('MyMemory HTTP ' + response.status);
      const data = await response.json();
      const result = String(data?.responseData?.translatedText || '').trim();
      if (!result || Number(data?.responseStatus) >= 400) throw new Error(data?.responseDetails || 'MyMemory returned empty text');
      translationCache.set(key, result);
      if (translationCache.size > 500) translationCache.delete(translationCache.keys().next().value);
      return result;
    } catch (e) { errors.push(String(e?.message || e)); }

    console.warn('All translation providers failed:', errors);
    return '翻译失败：网络无法连接翻译服务，请检查网络或稍后重试。';
  })();
  activeTranslations.set(key, task);
  try { return await task; }
  finally { activeTranslations.delete(key); }
});

app.whenReady().then(() => {
  accounts = readSavedAccounts().map(record => ({ ...record, view: null }));
  accounts.forEach(record => { record.view = createAccountView(record); });
  createWindow();
  if (accounts.length) showAccount(accounts[0].id);
});
app.on('window-all-closed', () => { if (process.platform !== 'darwin') app.quit(); });
app.on('activate', () => { if (BrowserWindow.getAllWindows().length === 0) { createWindow(); if (accounts.length) showAccount(accounts[0].id); } });
