'use strict';
const $=id=>document.getElementById(id), $$=q=>document.querySelectorAll(q);
const el=(tag,text)=>{const n=document.createElement(tag);if(text!==undefined)n.textContent=text;return n};
function icon(name){
 const svg=document.createElementNS('http://www.w3.org/2000/svg','svg');
 for(const [k,v] of Object.entries({viewBox:'0 0 24 24',fill:'none',stroke:'currentColor','stroke-width':'2','stroke-linecap':'round','stroke-linejoin':'round'}))svg.setAttribute(k,v);
 svg.innerHTML=Object.hasOwn(icons,name)?icons[name]:icons.star;return svg;
}
$$('[data-i]').forEach(b=>b.append(icon(b.dataset.i)));
const args=new URLSearchParams(location.hash.slice(1));
const local=location.hostname==='127.0.0.1';
const store={
 getItem(k){try{return (local?sessionStorage:localStorage).getItem(k)}catch{return null}},
 setItem(k,v){try{(local?sessionStorage:localStorage).setItem(k,v)}catch{notify('Salvataggio accesso non disponibile sul telefono',true)}},
 removeItem(k){try{(local?sessionStorage:localStorage).removeItem(k)}catch{}}
};
let token=local?(args.get('admin')||store.getItem('pocket')||''):(store.getItem('pocket')||args.get('pair')||'');
let mixing=false,retryTimer,lastLive=0;
function login(message){
 online=false;stopped=true;clearTimeout(retryTimer);$('retry').hidden=true;gate(message);$('login').hidden=local;$('pin').value='';
}
$('login').onsubmit=e=>{
 e.preventDefault();const pin=$('pin').value;if(!/^[0-9]{8}$/.test(pin))return;
 token=pin;stopped=false;$('login').hidden=true;gate('Associazione…');connect()
};

history.replaceState(null,'','/');
window.addEventListener('hashchange',()=>{if(location.hash.startsWith('#pair=')||location.hash.startsWith('#admin='))location.reload()});
let ws,admin=false,online=false,stopped=false,revision=0,layout,draft,page=0,selected=0,live={},num=0,qrLink='',recording=false,newProfile=false,toastId,qrTimer,dirty=false;
const cfg=()=>draft||layout,keys=()=>cfg().pages[page].keys,selectedKey=()=>keys()[selected];
const clone=o=>JSON.parse(JSON.stringify(o));
const options=(node,entries)=>node.replaceChildren(...entries.map(([v,l])=>new Option(l,v)));
const kinds={none:'Nessuna azione',sonarMute:'Sonar · Attiva / disattiva audio',mixer:'Apri Mixer Sonar',play:'Play / Pausa',next:'Traccia successiva',prev:'Traccia precedente',up:'Windows · Volume +',down:'Windows · Volume −',mute:'Windows · Muto',keys:'Scorciatoia o sequenza',open:'Apri programma, file o cartella',web:'Apri sito web',page:'Cambia profilo',mouse:'Batteria mouse POWERPLAY',headset:'Batteria G935'};
const palette=['#52E1BA','#74A9FF','#B89AFF','#FFB476','#FF839D','#FFDB67','#76DEFB','#B6E889'];
const blank=()=>({label:'',kind:'none',icon:'plus',color:palette[0],value:'',image:''});
function notify(text,bad=false){
 const t=$('toast');t.textContent=text;t.className=bad?'show bad':'show';clearTimeout(toastId);toastId=setTimeout(()=>t.className='',bad?3600:1400);
}
function send(type,extra={}){
 if(!local){
    if(!online)return notify('Connessione assente',true);
    phoneCommand(type,extra);return
 }
 if(!online||ws.readyState!==WebSocket.OPEN){notify('Connessione assente',true);return}
 ws.send(JSON.stringify({type,...extra}));
}
function gate(msg){$('gateMsg').textContent=msg;$('gate').hidden=false;document.querySelector('main').hidden=true}
function connect(){
 clearTimeout(retryTimer);
 if(!token){login(local?'Apri PocketDeck dall’icona del PC.':'Associa questo dispositivo una sola volta.');return}
 if(!local){syncPhone();return}
 const current=ws=new WebSocket('ws://'+location.host+'/ws');
 ws.onopen=()=>current.send(JSON.stringify({token}));
 ws.onclose=()=>{if(ws!==current)return;online=false;for(const s of strips.values()){clearTimeout(s.timer);s.timer=0;s.drag=false;s.hold=0;}document.querySelectorAll('dialog[open]').forEach(d=>d.close());if(!stopped){gate('Riconnessione al PC…');retryTimer=setTimeout(connect,2000)}};
 ws.onmessage=e=>{
 if(ws!==current)return;receive(JSON.parse(e.data));
 };
}
function receive(m){
 switch(m.type){
 case 'denied':{
    const alt=args.get('pair');store.removeItem('pocket');args.delete('pair');
    if(!local&&alt&&alt!==token){token=alt;setTimeout(connect,0);return}
    login(local?'Riapri PocketDeck dal PC.':token.length===8?'Codice errato o scaduto. Riprova con un nuovo codice.':'Accesso scaduto o revocato. Associa questo dispositivo.');break;
 }
 case 'ready':
    lastLive=Date.now();$('login').hidden=true;args.delete('pair');online=true;admin=m.admin;token=m.session||token;store.setItem('pocket',token);
    document.body.classList.toggle('remote',!admin);$('pair').disabled=!m.lan;break;
 case 'layout':
    layout=m.layout;revision=m.rev;
    if(!dirty||!draft){draft=null;dirty=false}
    page=Math.min(page,cfg().pages.length-1);$('gate').hidden=true;document.querySelector('main').hidden=false;draw();if(admin&&args.get('show')==='qr'){args.delete('show');document.getElementById('pair').click()}break;
 case 'live':lastLive=Date.now();live=m;meters();break;
 case 'mixed':{
    const ch=live.channels?.[m.channel];if(ch){if(m.level!=null)ch.level=m.level;if(m.mute!=null)ch.mute=m.mute;meters()}break;
 }
 case 'count':
    if(num<m.n&&$('pairing').open){$('pairing').close();notify('Telefono collegato')}
    num=m.n;$('count').textContent=num===1?'1 telefono collegato':num+' telefoni collegati';break;
 case 'qr':
    if(!$('pairing').open)break;
    const img=el('img');img.alt='QR di associazione';img.src='data:image/png;base64,'+m.img;
    $('code').textContent=m.pin.slice(0,4)+' '+m.pin.slice(4);$('qr').replaceChildren(img);qrLink=m.link;$('copy').disabled=false;
    clearInterval(qrTimer);const end=Date.now()+180000;
    const tick=()=>{let s=Math.max(0,Math.ceil((end-Date.now())/1000));$('expiry').textContent='QR e codice monouso · '+Math.floor(s/60)+':'+String(s%60).padStart(2,'0');
    if(!s){clearInterval(qrTimer);$('code').textContent='—';$('qr').textContent='QR scaduto';$('expiry').textContent='Genera un nuovo codice';$('copy').disabled=true}};
    tick();qrTimer=setInterval(tick,1000);break;
 case 'revoked':$('pairing').close();notify('Accessi revocati');break;
 case 'saved':draft=null;dirty=false;draw();notify('Modifiche salvate');break;
 case 'file':if(draft&&selectedKey().kind==='open'){$('value').value=m.path;selectedKey().value=m.path;changed()}break;
 case 'error':notify(m.text,true);break;
 case 'done':notify(m.text+' · OK');break;
 }
}
let generation=0,epoch='',syncing=false,failures=0;
async function requestPhone(type,extra={}){
 const abort=new AbortController(),timer=setTimeout(()=>abort.abort(),6000);
 try{
    const r=await fetch('/phone',{method:'POST',headers:{'Content-Type':'application/json','X-PocketDeck':'1'},
       body:JSON.stringify({type,token,rev:revision,epoch,...extra}),signal:abort.signal,cache:'no-store'});
    if(!r.ok)throw Object.assign(new Error('HTTP '+r.status),{status:r.status});
    return await r.json()
 }finally{clearTimeout(timer)}
}
function resetPhone(){
 generation++;syncing=false;online=false;failures=0;clearTimeout(retryTimer);
 for(const s of strips.values()){clearTimeout(s.timer);s.timer=0;s.drag=false;s.hold=0}
}
function retryPhone(){
 resetPhone();stopped=false;$('retry').hidden=true;$('login').hidden=true;
 gate('Connessione al PC…');connect()
}
$('retry').onclick=retryPhone;
async function syncPhone(){
 if(stopped||syncing)return;
 const ticket=generation;syncing=true;clearTimeout(retryTimer);
 try{
   const result=await requestPhone(online?'sync':'join',{visible:!document.hidden&&!document.querySelector('main').hidden&&$('gate').hidden&&!!document.querySelector('.tile,.strip')});
   if(ticket!==generation)return;
   if(result.session)receive({type:'ready',admin:false,session:result.session});
   epoch=result.epoch;
   if(result.config)receive(result.config);
   if(result.live)receive(result.live);
   if(!layout)throw Error('Griglia non disponibile');
   failures=0;lastLive=Date.now();$('retry').hidden=true;
   $('gate').hidden=true;document.querySelector('main').hidden=false;
   $('status').textContent='Connesso';
   retryTimer=setTimeout(syncPhone,document.hidden?4500:result.session?100:700)
 }catch(err){
   if(ticket!==generation)return;
   if(err.status===401){
      resetPhone();receive({type:'denied'});return
   }
   failures++;online=false;
   if(failures===1&&layout&&!document.querySelector('main').hidden){
      $('status').textContent='Riconnessione…'
   }else{
      gate(err.status?'Il PC ha risposto con errore '+err.status+'.':err instanceof TypeError||err.name==='AbortError'?'PC non raggiungibile. Controlla il Wi-Fi e PocketDeck sul PC.':'Errore di visualizzazione. Ricarica la pagina.');
      $('retry').hidden=false;
   }
   retryTimer=setTimeout(syncPhone,Math.min(6000,1500*failures))
 }finally{if(ticket===generation)syncing=false}
}
const pendingMix=new Map(),busyMix=new Set();
async function phoneCommand(type,extra){
 const id=type==='mix'?extra.channel+(extra.level!=null?'v':'m'):null;
 if(id&&busyMix.has(id)){pendingMix.set(id,extra);return}
 if(id)busyMix.add(id);
 const ticket=generation;
 try{
    const result=await requestPhone(type,extra);
    if(ticket===generation)receive(result)
 }catch(err){
    if(ticket!==generation)return;
    if(err.status===401||err.status===409){retryPhone();return}
    if(err.status!==429)notify('Comando non confermato',true)
 }finally{
    if(id){
      busyMix.delete(id);
      const next=pendingMix.get(id);pendingMix.delete(id);
      if(next&&ticket===generation&&online)phoneCommand(type,next)
    }
 }
}
function draw(){
 const c=cfg(),editing=!!draft&&!mixing;
 $('edit').classList.toggle('active',editing);$('edit').lastChild.textContent=editing?'Fine':'Modifica';
 document.querySelector('aside').hidden=!editing;$('tabs').replaceChildren();
 c.pages.forEach((p,i)=>{
    const b=el('button',p.name);b.className=!mixing&&i===page?'current':'';
    b.onclick=()=>switchPage(i);$('tabs').append(b)
 });
 const tab=el('button','Mixer Sonar');tab.id='mixTab';tab.className=mixing?'current':'';tab.onclick=openMixer;$('tabs').append(tab);
 for(const name of ['add','profile','edit'])$(name).hidden=mixing;
 $('tiles').hidden=mixing;$('mixer').hidden=!mixing;
 if(mixing){meters();return}
 $('tiles').style.setProperty('--cols',c.columns);$('tiles').style.setProperty('--rows',c.rows);
 drawKeys();if(editing)fields();
}
function switchPage(i){mixing=false;stopRecord();page=i;selected=0;draw();$('tabs').children[i]?.scrollIntoView({block:'nearest',inline:'nearest'})}
function drawKeys(){
 $('tiles').replaceChildren(...keys().map((k,i)=>{
    const b=el('button');b.className='tile'+(draft&&selected===i?' selected':'')+(k.kind==='none'&&!k.label&&!k.image?' empty':'');
    b.style.setProperty('--accent',k.color);b.setAttribute('aria-label',k.label||'Tasto '+(i+1));
    if(k.image){const img=el('img');img.src=k.image;img.draggable=false;b.append(img)}
    else b.append(icon(k.icon));
    if(k.label)b.append(el('span',k.label));
    b.append(el('em'),el('i'));
    b.onclick=()=>{
        if(draft){stopRecord();selected=i;drawKeys();fields();return}
        if(k.kind==='mixer'){openMixer();return}
        if(k.kind==='page'){switchPage(+k.value);return}
        if(k.kind==='none'){if(admin){selected=i;begin()}return}
        if(['mouse','headset'].includes(k.kind))return;
        b.classList.add('pressed');setTimeout(()=>b.classList.remove('pressed'),180);
        send('press',{page,key:i,rev:revision});
    };
    if(admin){
        b.oncontextmenu=e=>{e.preventDefault();selected=i;begin()};
        b.ondragover=e=>e.preventDefault();
        b.ondrop=e=>{e.preventDefault();selected=i;begin();loadImage(e.dataTransfer.files[0])};
    }
    return b;
 }));meters()
}
function meters(){
 if(!layout)return;
 updateMixer();
 $('sonar').lastElementChild.textContent=live.channels?.Master?'Sonar '+live.channels.Master.level+'%':'Sonar —';
 [...$('tiles').children].forEach((b,i)=>{
    const k=keys()[i];if(!k)return;const s=k.kind.startsWith('sonar')?live.channels?.[k.value]:null;
    b.classList.toggle('muted',!!s?.mute);b.style.setProperty('--level',s?s.level+'%':'0%');
    b.querySelector('em').textContent=s?(s.mute?'MUTO':s.level+'%'):['mouse','headset'].includes(k.kind)?live[k.kind]||'—':k.kind.startsWith('sonar')?'—':'';
    if(k.icon==='mic'&&!k.image&&b.dataset.muted!==String(!!s?.mute)){b.dataset.muted=String(!!s?.mute);b.querySelector('svg').replaceWith(icon(s?.mute?'mic-off':'mic'))}
 })
}
function begin(){if(!admin)return;draft??=clone(layout);draw()}
function changed(){dirty=true;drawKeys()}
function cancel(){
 if(dirty&&!confirm('Scartare le modifiche non salvate?'))return;
 stopRecord();draft=null;dirty=false;page=Math.min(page,layout.pages.length-1);selected=0;draw()
}
$('edit').onclick=()=>draft?cancel():begin();$('cancel').onclick=cancel;
$('save').onclick=()=>{stopRecord();send('save',{layout:draft,rev:revision})};
$('clear').onclick=()=>{keys()[selected]=blank();changed();fields()};
options($('kind'),Object.entries(kinds));
function fields(){
 const k=selectedKey();
 options($('kind'),Object.entries(k.kind==='sonarUp'||k.kind==='sonarDown'?{...kinds,[k.kind]:'Sonar · Regolazione precedente'}:kinds));$('keyTitle').textContent='Tasto '+String(selected+1).padStart(2,'0');
 $('label').value=k.label;$('kind').value=k.kind;
 const sonar=k.kind.startsWith('sonar'),path=['web','open'].includes(k.kind),choice=sonar||k.kind==='page';
 $('params').hidden=!path&&!choice&&k.kind!=='keys';
 $('value').parentElement.hidden=!path;$('browse').hidden=k.kind!=='open';$('value').value=k.value;
 $('value').placeholder=k.kind==='web'?'https://…':'Percorso completo';
 $('choice').hidden=!choice;$('macro').hidden=k.kind!=='keys';
 if(choice){
    options($('choice'),sonar?['Master','Game','Chat','Media','Aux','Mic'].map(v=>[v,v]):draft.pages.map((p,i)=>[i,p.name]));
    $('choice').value=k.value;
 }
 if(k.kind==='keys')showKeys();
 $('colors').replaceChildren(...palette.map(c=>{
    const b=el('button');b.style.background=c;b.title=c;b.classList.toggle('active',k.color===c);
    b.onclick=()=>{k.color=c;changed();fields()};return b
 }));
 $('icons').replaceChildren(...Object.keys(icons).sort().map(name=>{
    const b=el('button');b.title=name;b.append(icon(name));b.classList.toggle('active',name===k.icon&&!k.image);
    b.onclick=()=>{k.icon=name;k.image='';changed();fields()};return b
 }));
}
$('label').oninput=e=>{selectedKey().label=e.target.value;changed()};
$('kind').onchange=e=>{
 stopRecord();const k=selectedKey();k.kind=e.target.value;k.value=k.kind.startsWith('sonar')?'Master':k.kind==='page'?'0':'';
 changed();fields()
};
$('value').oninput=e=>{selectedKey().value=e.target.value.trim();changed()};
$('choice').onchange=e=>{selectedKey().value=e.target.value;changed()};
$('browse').onclick=()=>send('browse');
$('upload').onclick=()=>$('file').click();
$('file').onchange=e=>{loadImage(e.target.files[0]);e.target.value=''};
async function loadImage(file){
 if(!file)return;const k=selectedKey();
 try{
    if(!['image/jpeg','image/png','image/gif','image/webp'].includes(file.type)||file.size>16000000)throw Error();
    const img=await createImageBitmap(file);const c=el('canvas');c.width=c.height=112;
    const scale=112/Math.max(img.width,img.height),w=img.width*scale,h=img.height*scale;
    c.getContext('2d').drawImage(img,(112-w)/2,(112-h)/2,w,h);img.close();
    if(!draft)return;k.image=c.toDataURL('image/png');changed();fields()
 }catch{notify('Usa un’immagine PNG, JPG, GIF o WebP fino a 16 MB',true)}
}
function stopRecord(){recording=false;$('record').textContent='Registra';$('record').classList.remove('active')}
function showKeys(){
 const names={9:'Tab',13:'Invio',16:'Shift',17:'Ctrl',18:'Alt',32:'Spazio',37:'←',38:'↑',39:'→',40:'↓',46:'Canc',91:'Win'};
 $('sequence').textContent=selectedKey().value.split(';').map(s=>s.split('+').map(v=>names[v]||(+v>=112&&+v<=123?'F'+(+v-111):+v>=48&&+v<=90?String.fromCharCode(+v):v)).join(' + ')).join(' → ')||'Registra una combinazione alla volta.'
}
$('record').onclick=()=>{if(recording)return stopRecord();recording=true;$('record').classList.add('active');$('record').textContent='Premi i tasti…'};
$('resetKeys').onclick=()=>{stopRecord();selectedKey().value='';changed();showKeys()};
window.addEventListener('keydown',e=>{
 if(!recording)return;e.preventDefault();if(e.repeat||[16,17,18,91,92].includes(e.keyCode))return;
 stopRecord();if(e.key==='Escape')return;
 const chord=[e.ctrlKey&&17,e.shiftKey&&16,e.altKey&&18,e.metaKey&&91,e.keyCode].filter(Boolean).join('+');
 const k=selectedKey();k.value=[k.value,chord].filter(Boolean).join(';');changed();showKeys()
},true);
window.onblur=stopRecord;
window.onbeforeunload=e=>{if(dirty&&!stopped){e.preventDefault();e.returnValue=''}};
options($('cols'),[2,3,4,5,6].map(n=>[n,n]));options($('rows'),[2,3,4,5].map(n=>[n,n]));
function setup(add){
 if(add&&cfg().pages.length>=10)return notify('Massimo 10 profili',true);
 stopRecord();newProfile=add;$('pageName').value=add?'Profilo '+(cfg().pages.length+1):cfg().pages[page].name;
 $('cols').value=cfg().columns;$('rows').value=cfg().rows;$('deletePage').hidden=add||cfg().pages.length===1;
 $('settings').showModal()
}
$('add').onclick=()=>setup(true);$('profile').onclick=()=>setup(false);
$('applyGrid').onclick=()=>{
 const name=$('pageName').value.trim(),cols=+$('cols').value,rows=+$('rows').value,n=cols*rows;
 if(!name||cfg().pages.some((p,i)=>(newProfile||i!==page)&&p.name===name))return notify('Scegli un nome diverso',true);
 if(n<keys().length&&!confirm('Rimuovere i tasti oltre il numero '+n+' in tutti i profili?'))return;
 draft??=clone(layout);draft.columns=cols;draft.rows=rows;
 if(newProfile){draft.pages.push({name,keys:[]});page=draft.pages.length-1}else draft.pages[page].name=name;
 for(const p of draft.pages)p.keys=Array.from({length:n},(_,i)=>p.keys[i]||blank());
 dirty=true;selected=0;$('settings').close();draw()
};
$('deletePage').onclick=()=>{
 if(!confirm('Eliminare il profilo e i collegamenti a questa pagina?'))return;
 draft??=clone(layout);draft.pages.splice(page,1);
 for(const p of draft.pages)for(const k of p.keys)if(k.kind==='page'){
    if(+k.value===page){k.kind='none';k.value=''}else if(+k.value>page)k.value=String(+k.value-1)
 }
 dirty=true;page=selected=0;$('settings').close();draw()
};
$('pair').onclick=()=>{$('pairing').showModal();$('renew').click()};
$('renew').onclick=()=>{$('qr').textContent='Creazione QR…';$('copy').disabled=true;send('pair')};
$('pairing').onclose=()=>{if(online)send('dismiss');clearInterval(qrTimer);$('code').textContent='';qrLink='';$('qr').replaceChildren()};
$('copy').onclick=async()=>{try{await navigator.clipboard.writeText(qrLink);notify('Link copiato')}catch{notify('Copia non disponibile',true)}};
$('revoke').onclick=()=>send('revoke');
$$('[data-close]').forEach(b=>b.onclick=()=>b.closest('dialog').close());
$('full').onclick=async()=>{try{if(document.fullscreenElement)await document.exitFullscreen();else await document.documentElement.requestFullscreen()}catch{notify('Usa Aggiungi a schermata Home dal browser')}};
$('exit').onclick=()=>{if(confirm('Spegnere il server? MIDI to Sonar resterà attivo.')){stopped=true;send('exit');gate('Server spento. Riattivalo da MIDI to Sonar.')}};
function openMixer(){
 stopRecord();mixing=true;draw();
 $('mixTab').scrollIntoView({block:'nearest',inline:'nearest'})
}
const strips=new Map();
for(const [channel,name,symbol,color] of [
 ['Master','Master','volume-2','#52E1BA'],['Game','Gioco','gamepad-2','#74A9FF'],
 ['Chat','Chat','messages-square','#B89AFF'],['Media','Media','music','#FFB476'],
 ['Aux','Aux','audio-lines','#76DEFB'],['Mic','Microfono','mic','#FF839D']
]){
 const row=el('div'),label=el('div'),rail=el('input'),value=el('output'),mute=el('button');
 row.className='strip';row.style.setProperty('--color',color);
 label.className='channel';label.append(icon(symbol),el('span',name));
 rail.type='range';rail.min=0;rail.max=100;rail.step=1;rail.value=0;rail.id='vol'+channel;
 rail.setAttribute('aria-label','Volume '+name);value.htmlFor=rail.id;
 mute.setAttribute('aria-label','Muto '+name);mute.append(icon(channel==='Mic'?'mic-off':'volume-x'),el('span','Muto'));
 const state={rail,value,mute,row,drag:false,hold:0,timer:0,last:0};
 const show=n=>{value.textContent=n+'%';rail.style.setProperty('--fill',n+'%')};
 const commit=()=>{
   clearTimeout(state.timer);state.timer=0;
   if(!online||!live.channels?.[channel])return;
   state.last=Date.now();state.hold=state.last+650;
   send('mix',{channel,level:Number(rail.value)})
 };
 rail.onpointerdown=()=>{state.drag=true};
 rail.onpointerup=rail.onpointercancel=rail.onblur=()=>{state.drag=false;if(state.timer)commit()};
 rail.oninput=()=>{
   show(rail.value);state.hold=Date.now()+650;
   if(!state.timer)state.timer=setTimeout(commit,Math.max(0,75-(Date.now()-state.last)))
 };
 rail.onchange=()=>{state.drag=false;if(state.timer)commit()};
 mute.onclick=()=>{const c=live.channels?.[channel];if(!c)return;send('mix',{channel,mute:!c.mute})};
 state.show=show;strips.set(channel,state);row.append(label,rail,value,mute);$('mixer').append(row);
}
function updateMixer(){
 for(const [id,s] of strips){
    const c=live.channels?.[id];s.mute.disabled=s.rail.disabled=!c;
    s.mute.setAttribute('aria-pressed',String(!!c?.mute));s.row.classList.toggle('silent',!!c?.mute);
    if(!c){s.value.textContent='—';s.rail.style.setProperty('--fill','0%');continue}
    if(!s.drag&&Date.now()>=s.hold){s.rail.value=c.level;s.show(c.level)}
 }
}
function resume(){
 if(local||stopped||document.hidden||!token)return;
 if(syncing&&Date.now()-lastLive>8000){retryPhone();return}
 if(!syncing){clearTimeout(retryTimer);syncPhone()}
}
window.addEventListener('pageshow',e=>{if(e.persisted)resume()});
window.addEventListener('online',resume);
document.addEventListener('visibilitychange',resume);
connect();
