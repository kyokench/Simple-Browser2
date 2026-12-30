const $=s=>document.querySelector(s),paper=$('#paper'),canvas=$('canvas'),page=$('#page'),bridge=chrome.webview;
const status=s=>$('footer').textContent=s;
let pdf,bytes,number=1,zoom=0,busy=true,drag=null,marks=[],current,library;
const hint='黄色で強調したい範囲をドラッグしてください。保存前の操作は Ctrl+Z で取り消せます。';
function controls(){
  $('#prev').disabled=busy||number===1;
  $('#next').disabled=busy||number===pdf?.numPages;
  for(const id of ['#minus','#plus','#fit','#page'])$(id).disabled=busy;
  $('#undo').disabled=$('#save').disabled=busy||!marks.length;
  bridge.postMessage(marks.length?'dirty':'clean');
}
function overlay(m){
  const el=document.createElement('mark');
  for(const k of ['left','top','width','height'])el.style[k]=100*m[k]+'%';
  paper.append(el);return el;
}
function redraw(){
  paper.querySelectorAll('mark').forEach(n=>n.remove());
  marks.filter(m=>m.page===number).forEach(overlay);controls();
}
async function draw(n){
  if(!pdf||busy)return;
  busy=true;controls();
  try{
    const p=await pdf.getPage(n);
    const base=p.getViewport({scale:1});
    const scale=zoom||Math.min(2,Math.max(.2,($('main').clientWidth-56)/base.width));
    const v=p.getViewport({scale});
    const ratio=Math.min(devicePixelRatio,5000/Math.max(v.width,v.height));
    const next=document.createElement('canvas');
    next.width=Math.ceil(v.width*ratio);next.height=Math.ceil(v.height*ratio);
    await p.render({canvas:next,canvasContext:next.getContext('2d'),viewport:v,transform:[ratio,0,0,ratio,0,0]}).promise;
    canvas.width=next.width;canvas.height=next.height;
    canvas.getContext('2d').drawImage(next,0,0);
    paper.style.width=v.width+'px';paper.style.height=v.height+'px';
    if(number!==n)$('main').scrollTop=0;
    number=n;current=v;status(hint);
  }catch(e){status('ページを表示できません。'+e.message);}
  finally{busy=false;page.value=number;redraw();}
}
$('#prev').onclick=()=>draw(number-1);
$('#next').onclick=()=>draw(number+1);
page.onchange=()=>draw(Math.max(1,Math.min(pdf.numPages,Math.floor(+page.value))));
$('#fit').onclick=()=>{zoom=0;draw(number);};
for(const [id,k] of [['#minus',.8],['#plus',1.25]])$(id).onclick=()=>{zoom=Math.max(.2,Math.min(5,(current?.scale||1)*k));draw(number);};
function point(e){
  const r=paper.getBoundingClientRect(),limit=x=>Math.max(0,Math.min(1,x));
  return [limit((e.clientX-r.left)/r.width),limit((e.clientY-r.top)/r.height)];
}
paper.onpointerdown=e=>{
  if(!current||busy||!e.isPrimary||e.button!==0)return;
  paper.setPointerCapture(e.pointerId);drag={start:point(e),id:e.pointerId};
};
paper.onpointermove=e=>{
  if(drag?.id!==e.pointerId)return;
  const [x,y]=point(e),[a,b]=drag.start;
  drag.el?.remove();
  drag.m={page:number,left:Math.min(x,a),top:Math.min(y,b),width:Math.abs(x-a),height:Math.abs(y-b)};
  drag.el=overlay(drag.m);
};
paper.onpointerup=e=>{
  if(drag?.id!==e.pointerId)return;
  paper.onpointermove(e);
  const m=drag.m;drag=null;
  if(m.width*current.width>3&&m.height*current.height>2){
    const [a,b]=current.convertToPdfPoint(m.left*current.width,m.top*current.height);
    const [c,d]=current.convertToPdfPoint((m.left+m.width)*current.width,(m.top+m.height)*current.height);
    m.rect=[Math.min(a,c),Math.min(b,d),Math.max(a,c),Math.max(b,d)];
    marks.push(m);status('未保存のマーカー　'+marks.length+' 件');
  }
  redraw();
};
paper.onlostpointercapture=()=>{if(drag){drag=null;redraw();}};
$('#undo').onclick=()=>{marks.pop();redraw();status(marks.length?'未保存のマーカー　'+marks.length+' 件':hint);};
document.onkeydown=e=>{
  if(e.key==='Escape'&&drag){drag=null;redraw();}
  if(e.ctrlKey&&['s','z'].includes(e.key.toLowerCase())){
    e.preventDefault();$(e.key.toLowerCase()==='s'?'#save':'#undo').click();
  }
};
function annotate(doc,m){
  const ctx=doc.context,[x,y,r,t]=m.rect,w=r-x,h=t-y;
  const ap=ctx.formXObject([PDFLib.pushGraphicsState(),PDFLib.setGraphicsState('Yellow'),
    PDFLib.setFillingColor(PDFLib.rgb(1,.93,0)),PDFLib.rectangle(0,0,w,h),PDFLib.fill(),PDFLib.popGraphicsState()],
    {BBox:[0,0,w,h],Resources:{ExtGState:{Yellow:{Type:'ExtGState',BM:'Multiply',ca:.65}}}});
  const note=ctx.obj({Type:'Annot',Subtype:'Highlight',Rect:m.rect,QuadPoints:[x,t,r,t,x,y,r,y],
    C:[1,.93,0],CA:.65,F:4,AP:{N:ctx.register(ap)}});
  doc.getPage(m.page-1).node.addAnnot(ctx.register(note));
}
let pending,loadingTask;
$('#save').onclick=async()=>{
  if(busy||!marks.length)return;
  busy=true;controls();status('保存しています…');
  try{
    const doc=await PDFLib.PDFDocument.load(bytes,{updateMetadata:false});
    for(const m of marks)annotate(doc,m);
    pending=await doc.save({updateFieldAppearances:false});
    const check=await PDFLib.PDFDocument.load(pending);
    if(check.getPageCount()!==pdf.numPages)throw Error('ページ数が一致しません。');
    bridge.postMessage('begin');
    for(let i=0;i<pending.length;i+=49152)bridge.postMessage('data:'+btoa(String.fromCharCode(...pending.subarray(i,i+49152))));
    bridge.postMessage('save');
  }catch(e){bridge.postMessage('abort');busy=false;controls();status('保存できません。'+e.message);}
};
async function load(){
  loadingTask=library.getDocument({data:bytes.slice(),cMapUrl:location.origin+'/cmaps/',cMapPacked:true,
    standardFontDataUrl:location.origin+'/standard_fonts/',wasmUrl:location.origin+'/wasm/',isEvalSupported:false});
  pdf=await loadingTask.promise;
  page.max=pdf.numPages;$('#count').textContent='/ '+pdf.numPages;
  busy=false;await draw(number);
}
bridge.addEventListener('message',async e=>{
  if(e.data.startsWith('error:')){busy=false;controls();status(e.data.slice(6));return;}
  bytes=pending;pending=null;marks=[];controls();
  try{await loadingTask.destroy();await load();status('上書き保存しました。元のファイルの控え　'+e.data.slice(6));}
  catch(err){status('保存済みです。PDFを開き直してください。'+err.message);}
});
controls();
try{
  library=await import('./build/pdf.min.mjs');
  library.GlobalWorkerOptions.workerSrc='./build/pdf.worker.min.mjs';
  bytes=new Uint8Array(await (await fetch('document.pdf')).arrayBuffer());
  const doc=await PDFLib.PDFDocument.load(bytes,{updateMetadata:false});
  if(doc.catalog.get(PDFLib.PDFName.of('Perms'))||doc.getForm().getFields().some(f=>f instanceof PDFLib.PDFSignature))
    throw Error('署名欄のあるPDFには対応していません。');
  await load();
}catch(e){status('このPDFを編集できません。'+e.message);}
