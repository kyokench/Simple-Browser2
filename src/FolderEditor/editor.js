'use strict';
const $ = id => document.getElementById(id);
const paths = {
  code:'M8 6 2 12l6 6m8-12 6 6-6 6M14 3l-4 18',
  folder:'M2 6a2 2 0 0 1 2-2h5l3 3h8a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2ZM2 10h20',
  new:'M13 3H5v18h14V9l-6-6v6h6M9 15h6m-3-3v6',
  save:'M4 3h13l4 4v14H3V3ZM8 3v6h8V3M7 21v-8h10v8',
  find:'M17 10a7 7 0 1 1-14 0 7 7 0 0 1 14 0Zm-2 5 6 6',
  wrap:'M3 5h18M3 11h14a4 4 0 0 1 0 8h-4m3-3-3 3 3 3M3 17h5',
  refresh:'M20 10a8 8 0 1 0-1 7M20 4v6h-6'
};
function icon(name) {
  const svg = document.createElementNS('http://www.w3.org/2000/svg','svg');
  svg.setAttribute('viewBox','0 0 24 24');
  const p = document.createElementNS(svg.namespaceURI,'path');
  p.setAttribute('d',paths[name]);
  svg.append(p);
  return svg;
}
document.querySelectorAll('[data-icon]').forEach(n=>n.replaceWith(icon(n.dataset.icon)));
function el(tag, cls, value) {
  const node = document.createElement(tag);
  node.className = cls;
  if (value !== undefined) node.textContent = value;
  return node;
}
const modes = {
  html:'html',htm:'html',css:'css',scss:'scss',js:'javascript',mjs:'javascript',cjs:'javascript',
  jsx:'jsx',ts:'typescript',tsx:'tsx',json:'json',md:'markdown',markdown:'markdown',
  xml:'xml',svg:'xml',yaml:'yaml',yml:'yaml',toml:'toml',ini:'ini',cs:'csharp',
  py:'python',ps1:'powershell',sql:'sql',sh:'sh',java:'java',c:'c_cpp',cpp:'c_cpp',
  h:'c_cpp',php:'php',rb:'ruby',bat:'batchfile',cmd:'batchfile',lua:'lua',go:'golang',rs:'rust',diff:'diff'
};
function mode(name) { return Object.hasOwn(modes,ext(name)) ? modes[ext(name)] : 'text'; }
function ext(name) { return name.split('.').pop().toLowerCase(); }
function badge(name) {
  const colors={html:'#ff9d71',css:'#80baff',javascript:'#f7d86f',typescript:'#68aaff',markdown:'#c6a6ff',json:'#f4ce77',python:'#78dabc'};
  const type=mode(name);
  const node=el('span','badge',({html:'<>',css:'#',json:'{}',markdown:'M↓',text:'≡'})[type]||ext(name).slice(0,3).toUpperCase());
  node.style.color=colors[type]||'#88c8e8';
  return node;
}
const post = (action, data={}) => chrome.webview.postMessage({action,...data});
ace.config.set('basePath','/');
const editor=ace.edit('code',{
  theme:'ace/theme/tomorrow_night',fontFamily:'Consolas, "Meiryo UI", monospace',fontSize:15,
  showPrintMargin:false,highlightActiveLine:true,showFoldWidgets:true,displayIndentGuides:true,
  scrollPastEnd:0.35,animatedScroll:false,useWorker:false
});
editor.renderer.setPadding(14);
editor.renderer.setScrollMargin(10,10);
const docs = new Map(), folders = new Map([[0,$('tree')]]), expanded = new Set();
let active=null, root='', untitled=0, wrap=false, pending=null, closing=false;
const status = text => $('message').textContent=text;
const fileName = path => path.split('\\').pop();
function relative(path) {
  const prefix=root.endsWith('\\') ? root : root+'\\';
  return path && path.startsWith(prefix) ? path.slice(prefix.length) : path;
}
const menu=$('fileMenu'), dialog=$('nameDialog'), input=$('itemName');
function hideMenu(){menu.hidden=true;}
function showMenu(e,parent=0,entry=null){
  e.preventDefault();e.stopPropagation();
  if(pending||closing)return;
  const target=entry?.folder?entry.id:parent;
  $('createFile').onclick=()=>askName(target,null);
  $('renameItem').hidden=!entry;
  $('renameItem').onclick=()=>askName(parent,entry);
  menu.hidden=false;
  menu.style.left=Math.min(e.clientX,innerWidth-menu.offsetWidth-4)+'px';
  menu.style.top=Math.min(e.clientY,innerHeight-menu.offsetHeight-4)+'px';
  $('createFile').focus({preventScroll:true});
}
$('tree').oncontextmenu=$('root').oncontextmenu=e=>showMenu(e);
document.addEventListener('pointerdown',e=>{if(!menu.contains(e.target))hideMenu();},true);
window.addEventListener('blur',hideMenu);
$('tree').addEventListener('scroll',hideMenu);
$('cancelName').onclick=()=>dialog.close();
input.onkeydown=e=>{if(e.key==='Enter'&&!e.isComposing)$('acceptName').click();};
function askName(parent,entry){
  hideMenu();
  $('nameLabel').textContent=entry?'名前を変更':'新規ファイルを作成';
  $('acceptName').textContent=entry?'変更':'作成';
  input.value=entry?.name||'';
  input.placeholder='ファイル名（例：index.html）';
  dialog.showModal();
  input.focus();
  const dot=input.value.lastIndexOf('.');
  input.setSelectionRange(0,!entry?.folder&&dot>0?dot:input.value.length);
  $('acceptName').onclick=async()=>{
    const name=input.value;
    if(!name.trim()){input.focus();return;}
    dialog.close();
    if(entry&&name===entry.name)return;
    const reply=await request(entry?'rename':'create',{id:entry?entry.id:parent,name});
    if(reply.action==='created'){
      if(parent)expanded.add(parent);
      post('tree',{id:0});
    }else if(reply.action==='renamed'){
      for(const [id,path] of Object.entries(reply.changes))updatePath(docs.get(Number(id)),path);
      select(active);
      post('tree',{id:0});
      status('名前を変更しました   '+name);
    }else if(reply.action==='cancel'){
      dialog.showModal();input.focus();input.select();
    }
  };
}
function updatePath(d,path){
  d.path=path;d.name=fileName(path);
  d.title.textContent=d.name;d.tab.title=path;
  d.tab.firstChild.replaceWith(badge(d.name));
  d.session.setMode('ace/mode/'+mode(d.name));
}
async function switchFolder(){
  hideMenu();
  if(pending||closing)return;
  closing=true;
  try{
    if((await request('pickFolder')).action!=='picked')return;
    for(const d of docs.values())if(!await canClose(d))return;
    await request('switchFolder');
  }finally{closing=false;}
}
$('switch').onclick=$('chooseFolder').onclick=switchFolder;
function initFolder(m){
  hideMenu();
  if(docs.size)editor.setSession(ace.createEditSession(''));
  for(const d of docs.values()){d.tab.remove();d.session.destroy();}
  docs.clear();expanded.clear();folders.clear();folders.set(0,$('tree'));
  $('tree').replaceChildren();untitled=0;
  root=m.root;$('rootName').textContent=m.name;$('root').title=root;
  select(null);complete(m);
}
function tree(msg) {
  const parent=folders.get(msg.id);
  if(!parent || !parent.isConnected)return;
  parent.replaceChildren();
  if(!msg.entries.length)parent.append(el('div','row','（空のフォルダ）'));
  for(const entry of msg.entries) {
    const button=el('button','row');
    button.title=entry.name;
    button.oncontextmenu=e=>showMenu(e,msg.id,entry);
    const arrow=el('span','chevron',entry.folder?'›':'');
    button.append(arrow,entry.folder?icon('folder'):badge(entry.name),el('span','truncate',entry.name));
    parent.append(button);
    if(entry.folder){
      const children=el('div','children');
      children.style.marginLeft='14px';
      children.hidden=true;
      children.oncontextmenu=e=>showMenu(e,entry.id);
      parent.append(children);
      folders.set(entry.id,children);
      button.onclick=()=>{
        children.hidden=!children.hidden;
        arrow.textContent=children.hidden?'›':'⌄';
        if(children.hidden)expanded.delete(entry.id);
        else {expanded.add(entry.id);post('tree',{id:entry.id});}
      };
      if(expanded.has(entry.id))button.click();
    } else {
      button.dataset.file=(parent.dataset.path||'')+entry.name;
      button.onclick=()=>post('open',{id:entry.id});
    }
    if(entry.folder)folders.get(entry.id).dataset.path=(parent.dataset.path||'')+entry.name+'\\';
  }
  highlight();
}
function highlight(){
  document.querySelectorAll('[data-file]').forEach(row=>row.classList.toggle('current',row.dataset.file===relative(active?.path)));
}
function position(){
  const p=editor.getCursorPosition();
  $('position').textContent=active?(p.row+1)+' 行   '+(p.column+1)+' 列':'';
}
function buttons(){
  for(const key of ['save','as','find','replace','wrap','run']) $(key).disabled=!active;
  $('all').disabled=![...docs.values()].some(d=>d.dirty||!d.path);
}
function mark(d){
  d.tab.classList.toggle('dirty',d.dirty);
  d.close.textContent=d.dirty?'●':'×';
  buttons();
}
function select(d){
  if(active)active.tab.classList.remove('active');
  active=d;
  $('empty').hidden=!!d;
  $('code').inert=!d;
  if(d){
    d.tab.classList.add('active');
    d.tab.scrollIntoView({block:'nearest',inline:'nearest'});
    editor.setSession(d.session);
    d.session.setUseWrapMode(wrap);
    editor.resize();
    editor.focus();
  }
  $('path').textContent=d ? (relative(d.path)||d.name) : root;
  $('path').title=d?.path||root;
  $('encoding').textContent=d?.encoding.toUpperCase()||'';
  $('language').textContent=d?mode(d.name).toUpperCase():'';
  $('eol').textContent=d?.eol||'';
  status(d?docs.size+' 件のファイルを開いています':'フォルダを開きました');
  highlight();position();buttons();
}
editor.on('changeSelection',position);
function openDoc(m){
  const name=m.path?fileName(m.path):'無題 '+(++untitled);
  const session=ace.createEditSession(m.text);
  session.setUseWorker(false);
  session.setMode('ace/mode/'+mode(name));
  session.setNewLineMode('unix');
  const tab=el('div','tab'), close=el('button','','×'), title=el('span','truncate',name);
  const d={id:m.id,name,path:m.path,encoding:m.encoding,eol:m.eol,session,tab,close,title,dirty:false};
  docs.set(d.id,d);
  tab.title=d.path||name;
  close.title='タブを閉じる  Ctrl+W';
  close.onclick=e=>{e.stopPropagation();closeDoc(d)};
  tab.onclick=()=>select(d);
  tab.onauxclick=e=>{if(e.button===1)closeDoc(d)};
  tab.append(badge(name),title,close);
  $('tabs').append(tab);
  session.on('change',()=>{if(!d.dirty){d.dirty=true;mark(d);}});
  select(d);
}
function request(action,data){
  return new Promise(resolve=>{
    pending=resolve;
    document.body.inert=true;
    post(action,data);
  });
}
function complete(m){
  if(!pending)return;
  const resolve=pending;
  pending=null;
  document.body.inert=false;
  resolve(m);
}
async function save(d=active,saveAs=false){
  if(!d||pending)return false;
  if(!d.dirty && d.path && !saveAs)return true;
  const r=await request('save',{id:d.id,saveAs,text:d.session.getValue()});
  if(r.action!=='saved'){editor.focus();return false;}
  if(d.path!==r.path){
    updatePath(d,r.path);
    post('tree',{id:0});
  }
  d.dirty=false;mark(d);select(active);
  status('保存しました   '+d.name);
  return true;
}
async function saveAll(){
  if(pending)return;
  for(const d of docs.values())if(!await save(d))return;
  status('すべて保存しました');
}
async function canClose(d){
  if(!d.dirty)return true;
  select(d);
  const r=await request('confirm',{id:d.id,name:relative(d.path)||d.name});
  if(r.result==='Yes')return save(d);
  if(r.result!=='No')editor.focus();
  return r.result==='No';
}
async function closeDoc(d){
  if(!d||pending||closing||!await canClose(d))return;
  const index=[...docs.keys()].indexOf(d.id);
  docs.delete(d.id);
  d.tab.remove();
  if(active===d){
    const rest=[...docs.values()];
    if(!rest.length)editor.setSession(ace.createEditSession(''));
    select(rest[Math.min(index,rest.length-1)]||null);
  }
  d.session.destroy();
  post('closed',{id:d.id});
}
async function exit(){
  if(pending||closing)return;
  closing=true;
  for(const d of docs.values())if(!await canClose(d)){closing=false;editor.focus();return;}
  post('exit');
}
$('new').onclick=$('start').onclick=()=>post('new');
$('refresh').onclick=()=>post('tree',{id:0});
$('save').onclick=()=>save();
$('all').onclick=saveAll;
$('as').onclick=()=>save(active,true);
$('run').onclick=async()=>{
  const d=active;
  if(!d||closing||pending)return;
  if((d.dirty||!d.path)&&!confirm('変更を保存して実行の確認に進みますか？'))return;
  if(!await save(d))return;
  const result=await request('run',{id:d.id});
  if(result.action==='launched')status('起動しました　'+d.name);
  editor.focus();
};
$('find').onclick=()=>editor.execCommand('find');
$('replace').onclick=()=>editor.execCommand('replace');
$('wrap').onclick=()=>{
  wrap=!wrap;
  $('wrap').classList.toggle('on',wrap);
  active.session.setUseWrapMode(wrap);
  editor.focus();
};
const grip=$('resize');
grip.onpointerdown=e=>grip.setPointerCapture(e.pointerId);
grip.onpointermove=e=>{
  if(!grip.hasPointerCapture(e.pointerId))return;
  document.documentElement.style.setProperty('--width',Math.min(innerWidth-330,Math.max(145,e.clientX))+'px');
  editor.resize();
};
window.addEventListener('keydown',e=>{
  if(pending||e.isComposing||dialog.open)return;
  if(e.key==='Escape')hideMenu();
  if(e.key==='F5'){
    e.preventDefault();e.stopPropagation();
    if(!e.repeat){if(e.ctrlKey)$('run').click();else post('tree',{id:0});}
    return;
  }
  const key=e.key.toLowerCase();
  let command;
  if(e.ctrlKey){
    command=({o:'switch',n:'new',s:e.shiftKey?'as':e.altKey?'all':'save',f:'find',h:'replace',w:'close',tab:'cycle'})[key];
  }else if(e.altKey && key==='z')command='wrap';
  if(!command)return;
  e.preventDefault();e.stopPropagation();
  if(command==='close')closeDoc(active);
  else if(command==='cycle'&&active){
    const list=[...docs.values()];
    select(list[(list.indexOf(active)+(e.shiftKey?-1:1)+list.length)%list.length]);
  }else if($(command))$(command).click();
},true);
chrome.webview.addEventListener('message',e=>{
  const m=e.data;
  switch(m.action){
    case 'init': initFolder(m);break;
    case 'tree': tree(m);break;
    case 'open': openDoc(m);break;
    case 'select': select(docs.get(m.id));break;
    case 'launched':case 'created':case 'renamed':case 'picked':case 'saved':case 'answer':case 'cancel':complete(m);break;
    case 'exit':exit();break;
  }
});
post('ready');
