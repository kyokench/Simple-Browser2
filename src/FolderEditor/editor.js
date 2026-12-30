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
const workbook=name=>/[.](xls[xmb]?|xlt[xm]?)$/i.test(name);
const wordFile=name=>/[.](doc[xm]?|dot[xm]?)$/i.test(name);
function showMenu(e,parent=0,entry=null){
  e.preventDefault();e.stopPropagation();
  if(pending||closing)return;
  const target=entry?.folder?entry.id:parent;
  const file=entry&&!entry.folder;
  $('openBrowserFile').hidden=!file||(!entry.image&&ext(entry.name)!=='pdf');
  $('openBrowserFile').textContent=entry?.image?'シンプルブラウザで画像を開く':'シンプルブラウザでPDFを開く';
  $('openBrowserFile').onclick=()=>{hideMenu();request('openBrowserFile',{id:entry.id});};
  $('pasteFiles').onclick=()=>pasteFiles(target);
  $('createFolder').onclick=()=>askName(target,null,'mkdir');
  $('cutFile').hidden=$('copyFile').hidden=$('duplicate').hidden=!file;
  $('cutFile').onclick=()=>cutFile(entry);
  $('copyFile').onclick=async()=>{
    hideMenu();
    if((await request('copy',{id:entry.id})).action==='copied')status(entry.name+' をコピーしました');
  };
  $('duplicate').onclick=()=>askName(parent,entry,'duplicate');
  $('excel').hidden=!file||!workbook(entry.name);
  $('word').hidden=!file||!wordFile(entry.name);
  $('word').onclick=()=>{hideMenu();request('word',{id:entry.id});};
  const pdf=$('officePdf');
  const txt=file&&/[.]txt$/i.test(entry.name);
  const image=file&&entry.image;
  pdf.hidden=!image&&!txt&&$('excel').hidden&&$('word').hidden;
  pdf.textContent=image?'画像ファイルをPDFにする…':txt?'テキストファイルをPDFにする…':$('excel').hidden?'WordファイルをPDFにする…':'ExcelファイルをPDFにする…';
  pdf.title=image?'画像全体をA4の1ページに配置':txt?'保存済みの内容を変換':$('excel').hidden?'文書全体':'保存時のアクティブシートのみ';
  pdf.onclick=async()=>{
    hideMenu();
    status('PDFの保存先を選択してください');
    const result=await request('officePdf',{id:entry.id});
    $('printText').textContent='';
    if(result.action==='exported'){
      post('tree',{id:parent});
      status('PDFを保存しました　'+result.path);
    }else status('PDFは保存されませんでした');
  };
  $('builtinExcel').hidden=!file||!/[.]xlsx$/i.test(entry.name);
  $('embedExcel').hidden=$('builtinExcel').hidden;
  $('embedExcel').onclick=()=>{hideMenu();request('embedWorkbook',{id:entry.id});};
  for(const key of ['excel','builtinExcel'])$(key).onclick=()=>{
    hideMenu();
    request('workbook',{id:entry.id,builtin:key==='builtinExcel'});
  };
  $('createFile').onclick=()=>askName(target,null);
  $('renameItem').hidden=!entry;
  $('renameItem').onclick=()=>askName(parent,entry);
  $('deleteItem').hidden=!entry;
  $('deleteItem').firstChild.textContent=entry?.folder?'フォルダを削除… ':'ファイルを削除… ';
  $('deleteItem').onclick=()=>deleteItem(parent,entry);
  menu.hidden=false;
  menu.style.left=Math.min(e.clientX,innerWidth-menu.offsetWidth-4)+'px';
  menu.style.top=Math.min(e.clientY,innerHeight-menu.offsetHeight-4)+'px';
  $('createFile').focus({preventScroll:true});
}
async function cutFile(entry){
  hideMenu();
  if((await request('cut',{id:entry.id})).action==='cut')
    status(entry.name+' を切り取りました。移動先で貼り付けてください');
}
async function pasteFiles(target){
  hideMenu();
  const reply=await request('paste',{id:target});
  if(reply.action!=='pasted')return;
  if(!reply.count){status('移動元と移動先が同じです');return;}
  if(target&&!expanded.has(target)){expanded.add(target);post('tree',{id:0});}
  status(reply.count+(reply.move?' 件のファイルを移動しました':' 件のファイルを貼り付けました'));
}
$('tree').oncontextmenu=$('root').oncontextmenu=e=>showMenu(e);
document.addEventListener('pointerdown',e=>{if(!menu.contains(e.target))hideMenu();},true);
window.addEventListener('blur',hideMenu);
$('tree').addEventListener('scroll',hideMenu);
$('cancelName').onclick=()=>dialog.close();
input.onkeydown=e=>{if(e.key==='Enter'&&!e.isComposing)$('acceptName').click();};
function askName(parent,entry,action=entry?'rename':'create'){
  hideMenu();
  $('nameLabel').textContent={rename:'名前を変更',create:'新規ファイルを作成',mkdir:'新規フォルダを作成',duplicate:'保存済みのファイルを複製'}[action];
  $('acceptName').textContent=action==='rename'?'変更':action==='duplicate'?'複製':'作成';
  input.value=entry?.name||'';
  if(action==='duplicate'){
    const pos=entry.name.lastIndexOf('.');
    input.value=pos>0?entry.name.slice(0,pos)+' - コピー'+entry.name.slice(pos):entry.name+' - コピー';
  }
  input.placeholder=action==='mkdir'||entry?.folder?'フォルダ名':'ファイル名（例：index.html）';
  dialog.showModal();
  input.focus();
  const dot=input.value.lastIndexOf('.');
  input.setSelectionRange(0,!entry?.folder&&dot>0?dot:input.value.length);
  $('acceptName').onclick=async()=>{
    const name=input.value;
    if(!name.trim()){input.focus();return;}
    dialog.close();
    if(entry&&name===entry.name)return;
    const reply=await request(action,{id:entry?entry.id:parent,name});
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
async function deleteItem(parent,entry){
  if(!entry||pending||closing||dialog.open)return;
  hideMenu();
  const dirty=[...docs.values()].filter(d=>d.dirty).map(d=>d.id);
  const reply=await request('delete',{id:entry.id,folder:entry.folder,dirty});
  if(reply.action!=='deleted')return;
  for(const id of reply.opened)if(docs.has(id))removeDoc(docs.get(id));
  if(entry.folder){expanded.delete(entry.id);folders.delete(entry.id);}
  post('tree',{id:parent});
  status(entry.name+' を削除しました');
}
$('root').dataset.folder='0';
function enableFileMove(button,entry,parent){
  button.onpointerdown=start=>{
    if(start.button!==0||!start.isPrimary||pending||closing)return;
    const pointer=start.pointerId;
    let dragging=false,target=null,scroll=0,frame=0;
    const treeView=$('tree');
    function highlightTarget(x,y){
      const row=document.elementFromPoint(x,y)?.closest('[data-folder]');
      target?.classList.remove('dropTarget');
      target=row&&Number(row.dataset.folder)!==parent?row:null;
      target?.classList.add('dropTarget');
    }
    function finish(){
      cancelAnimationFrame(frame);
      button.onpointermove=button.onpointerup=button.onlostpointercapture=null;
      document.removeEventListener('keydown',cancel,true);
      if(button.hasPointerCapture(pointer))button.releasePointerCapture(pointer);
      button.classList.remove('dragSource');
      target?.classList.remove('dropTarget');
      document.body.classList.remove('movingFile');
    }
    function cancel(e){if(e.key==='Escape')finish();}
    document.addEventListener('keydown',cancel,true);
    button.setPointerCapture(pointer);
    button.onlostpointercapture=finish;
    button.onpointermove=e=>{
      if(!dragging&&Math.hypot(e.clientX-start.clientX,e.clientY-start.clientY)<6)return;
      dragging=true;
      button.classList.add('dragSource');
      document.body.classList.add('movingFile');
      const r=treeView.getBoundingClientRect();
      scroll=e.clientY<r.top+22?-6:e.clientY>r.bottom-22?6:0;
      cancelAnimationFrame(frame);
      function tick(){
        highlightTarget(e.clientX,e.clientY);
        if(scroll){treeView.scrollTop+=scroll;frame=requestAnimationFrame(tick);}
      }
      tick();
    };
    button.onpointerup=async e=>{
      if(dragging)highlightTarget(e.clientX,e.clientY);
      finish();
      if(!dragging)return;
      const block=click=>click.stopImmediatePropagation();
      button.addEventListener('click',block,true);
      setTimeout(()=>button.removeEventListener('click',block,true),0);
      if(!target||pending||closing)return;
      const dest=Number(target.dataset.folder);
      const reply=await request('moveFile',{id:entry.id,parent:dest});
      if(reply.moved){
        if(dest)expanded.add(dest);
        post('tree',{id:0});
        status(entry.name+' を移動しました');
      }
    };
  };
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
    button.onkeydown=e=>{
      if(e.ctrlKey&&!e.isComposing&&!pending&&!closing&&!dialog.open){
        const key=e.key.toLowerCase();
        if(key==='v'||(key==='x'&&!entry.folder)){
          e.preventDefault();e.stopPropagation();
          if(!e.repeat){
            if(key==='x')cutFile(entry);
            else pasteFiles(entry.folder?entry.id:msg.id);
          }
          return;
        }
      }
      if(e.key!=='Delete'||e.isComposing)return;
      e.preventDefault();e.stopPropagation();
      if(!e.repeat)deleteItem(msg.id,entry);
    };
    const arrow=el('span','chevron',entry.folder?'›':'');
    button.append(arrow,entry.folder?icon('folder'):badge(entry.name),el('span','truncate',entry.name));
    parent.append(button);
    if(entry.folder){
      button.dataset.folder=entry.id;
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
      enableFileMove(button,entry,msg.id);
      if(entry.image||ext(entry.name)==='pdf'){
        button.onclick=()=>status('右クリックからシンプルブラウザで開けます');
      }else if(workbook(entry.name)||wordFile(entry.name)){
        button.onclick=()=>status('右クリックで開く方法やPDFへの変換を選べます');
      }else{
        button.onclick=()=>post('open',{id:entry.id});
        button.ondblclick=()=>editor.focus();
      }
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
  removeDoc(d);
  post('closed',{id:d.id});
}
function removeDoc(d){
  const index=[...docs.keys()].indexOf(d.id);
  docs.delete(d.id);
  d.tab.remove();
  if(active===d){
    const rest=[...docs.values()];
    if(!rest.length)editor.setSession(ace.createEditSession(''));
    select(rest[Math.min(index,rest.length-1)]||null);
  }
  d.session.destroy();
}
async function exit(){
  if(closing)return;
  if(pending){post('cancelExit');return;}
  closing=true;
  for(const d of docs.values())if(!await canClose(d)){closing=false;post('cancelExit');editor.focus();return;}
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
    case 'open':case 'select':{
      const row=document.activeElement;
      if(m.action==='open')openDoc(m);else select(docs.get(m.id));
      if(row.matches('[data-file]'))row.focus({preventScroll:true});
      break;
    }
    case 'exporting':status('PDFに変換しています…');break;
    case 'moved':
      for(const [id,path] of Object.entries(m.changes))updatePath(docs.get(Number(id)),path);
      if(active&&m.changes[active.id])select(active);
      break;
    case 'moveDone':case 'cut':case 'exported':case 'pasted':case 'copied':case 'deleted':
    case 'launched':case 'created':case 'renamed':case 'picked':case 'saved':case 'answer':case 'cancel':complete(m);break;
    case 'exit':exit();break;
  }
});
post('ready');
