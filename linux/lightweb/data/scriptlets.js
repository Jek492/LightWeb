(()=>{const h=location.hostname.toLowerCase();if(!h)return;
__DATA__const U=__USER__;
const keys=[];for(let p=h;;){keys.push(p);const j=p.lastIndexOf('.');if(j>0)keys.push(p.slice(0,j)+'.*');const i=p.indexOf('.');if(i<0)break;p=p.slice(i+1);}
if(keys.some(k=>U.includes(k)))return;
const get=(D,k)=>{const m='\n'+k+'\t',i=D.indexOf(m);if(i<0)return[];const b=i+m.length;return D.slice(b,D.indexOf('\n',b)).split(',').map(x=>parseInt(x,36));};
const call=o=>T.slice(o,T.indexOf('\n',o)).split('\t');
let C=[],X=[];for(const k of keys){C=C.concat(get(S,k));X=X.concat(get(E,k));}
if(!C.length||X.some(o=>!call(o)[0]))return;
const JP=JSON.parse,JS=JSON.stringify,W=window;
const M='lw'+Math.random().toString(36).slice(2);
W.addEventListener('error',e=>{if(String(e.message||'').includes(M)){e.preventDefault();e.stopImmediatePropagation();}},true);
const R=s=>{if(s==null||s==='')return/^/;const m=/^\/(.+)\/([dimsuvy]*)$/.exec(s);if(m){try{return new RegExp(m[1],m[2]);}catch(e){return/(?!)/;}}return new RegExp(String(s).replace(/[.*+?^${}()|[\]\\]/g,'\\$&'));};
const P=s=>{s=s==null?'':String(s);const n=s.startsWith('!');const r=R(n?s.slice(1):s);return x=>r.test(String(x))!==n;};
const own=(o,k)=>Object.prototype.hasOwnProperty.call(o,k);
const trap=(chain,mk)=>{const go=(o,path)=>{const i=path.indexOf('.'),p=i<0?path:path.slice(0,i);
    const d=Object.getOwnPropertyDescriptor(o,p);if(d&&!d.configurable)return;let v;try{v=o[p];}catch(e){}
    if(i<0){try{Object.defineProperty(o,p,Object.assign({configurable:true,enumerable:true},mk(v)));}catch(e){}return;}
    const rest=path.slice(i+1);if(v instanceof Object||(typeof v==='object'&&v!==null)){go(v,rest);return;}
    let cur=v;try{Object.defineProperty(o,p,{configurable:true,enumerable:true,get(){return cur;},set(x){cur=x;if(x instanceof Object)go(x,rest);}});}catch(e){}};
  go(W,String(chain).replace(/^window\./,''));};
const K=raw=>{const t={undefined:[undefined],false:[false],true:[true],null:[null],'':[''],"''":[''],'""':[''],emptyStr:[''],
    noopFunc:[function(){}],trueFunc:[function(){return true;}],falseFunc:[function(){return false;}],throwFunc:[function(){throw new Error(M);}],
    noopCallbackFunc:[function(){return function(){};}],emptyObj:[{}],emptyArr:[[]],yes:['yes'],no:['no'],NaN:[NaN],Infinity:[Infinity],'-Infinity':[-Infinity]};
  raw=raw==null?'':String(raw);if(own(t,raw))return t[raw];if(/^-?\d+(\.\d+)?$/.test(raw))return[Number(raw)];return null;};
const KNOWN=new Set(['url','method','headers','body','credentials','cache','mode','redirect','referrer','referrerPolicy','integrity','keepalive','signal','duplex']);
const props=s=>{const out=[];for(const part of String(s||'').split(/\s+/)){if(!part)continue;if(part==='*'){out.push(['url',/^/]);continue;}
    const i=part.indexOf(':');if(i>0&&KNOWN.has(part.slice(0,i)))out.push([part.slice(0,i),R(part.slice(i+1))]);else out.push(['url',R(part)]);}return out;};
const mt=(pp,d)=>pp.every(([k,r])=>d[k]!==undefined&&r.test(String(d[k])));
const freq=a=>{let d={};try{const i=a[0];d=i instanceof Request?{url:i.url,method:i.method,mode:i.mode,credentials:i.credentials,cache:i.cache,redirect:i.redirect,referrer:i.referrer}:{url:String(i)};
    if(a[1]&&typeof a[1]==='object')for(const k in a[1])d[k]=a[1][k];}catch(e){}return d;};
const kv=ex=>{const o={};for(let i=0;i+1<ex.length;i+=2)o[ex[i]]=ex[i+1];return o;};
const jw=(o,parts,i,cb)=>{if(o===null||typeof o!=='object')return;const k=parts[i],last=i===parts.length-1;
    const ks=(k==='[]'||k==='*')?Object.keys(o):own(o,k)?[k]:[];for(const x of ks){if(last)cb(o,x);else jw(o[x],parts,i+1,cb);}};
const prune=(o,pp,np)=>{if(!o||typeof o!=='object')return o;const A=String(pp||'').split(/ +/).filter(Boolean),N=String(np||'').split(/ +/).filter(Boolean);if(!A.length)return o;
    for(const n of N){let f=false;jw(o,n.split('.'),0,()=>{f=true;});if(!f)return o;}
    for(const p of A)jw(o,p.split('.'),0,(w,k)=>{try{delete w[k];}catch(e){}});return o;};
const ready=(beh,run)=>{beh=String(beh||'');const go=()=>{run();if(beh.includes('stay')&&document.documentElement){let q=0;new MutationObserver(()=>{if(q)return;q=1;requestAnimationFrame(()=>{q=0;run();});}).observe(document.documentElement,{childList:true,subtree:true,attributes:true});}};
    if(beh.includes('asap')&&document.documentElement)return go();
    if(beh.includes('complete')){if(document.readyState==='complete')go();else W.addEventListener('load',go,{once:true});return;}
    if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',go,{once:true});else go();};
const wrap=(o,k,h)=>{try{const f=o[k];if(typeof f!=='function')return;o[k]=new Proxy(f,{apply:(t,th,a)=>h(t,th,a)});}catch(e){}};
const timer=(name,needle,delay)=>{if(!needle&&!delay)return;const t=P(needle);let dn=false,dv=null;if(delay){dn=String(delay).startsWith('!');dv=Number(dn?String(delay).slice(1):delay);}
    wrap(W,name,(f,th,a)=>{let s='';try{s=String(a[0]);}catch(e){}if(t(s)&&(dv===null||(Number(a[1]||0)===dv)!==dn))return Reflect.apply(f,th,[function(){},a[1]]);return Reflect.apply(f,th,a);});};
const boost=(name,needle,delay,b)=>{const t=P(needle),d=delay==null||delay===''?1000:delay,k=Math.max(0.001,Math.min(50,Number(b)||0.05));
    wrap(W,name,(f,th,a)=>{let s='';try{s=String(a[0]);}catch(e){}if(t(s)&&(d==='*'||Number(a[1])===Number(d)))a[1]=Number(a[1])*k;return Reflect.apply(f,th,a);});};
const store=(which,key,val)=>{if(!key)return;try{const st=W[which];if(val==='$remove$'){const r=R(key);for(const k of Object.keys(st))if(k===key||(String(key).startsWith('/')&&r.test(k)))st.removeItem(k);return;}
    const ok={undefined:1,false:1,true:1,null:1,'':1,emptyArr:1,emptyObj:1,yes:1,no:1,on:1,off:1,accept:1,accepted:1,reject:1,rejected:1,allowed:1,denied:1};
    if(val==null||val==='undefined'){st.removeItem(key);return;}let v=String(val);if(!own(ok,v)&&!/^-?\d+$/.test(v))return;if(v==='emptyArr')v='[]';else if(v==='emptyObj')v='{}';st.setItem(key,v);}catch(e){}};
const L={
  'set'(chain,raw,how){const k=K(raw);if(!k||!chain)return;let v=k[0];const c=v;
    if(how==='asFunction')v=function(){return c;};else if(how==='asCallback')v=function(){return function(){return c;};};
    else if(how==='asResolved')v=Promise.resolve(c);else if(how==='asRejected'){v=Promise.reject(c);v.catch(()=>{});}
    trap(chain,()=>({get(){return v;},set(){}}));},
  aopr(chain){if(chain)trap(chain,()=>({get(){throw new ReferenceError(M);},set(){}}));},
  aopw(chain){if(chain)trap(chain,cur=>{const v=cur;return{get(){return v;},set(){throw new ReferenceError(M);}};});},
  acs(chain,needle,ctx){if(!chain)return;const rn=R(needle),rc=ctx?R(ctx):null,me=document.currentScript;
    const chk=()=>{const s=document.currentScript;if(!(s instanceof HTMLScriptElement)||s===me)return;if(rc&&!rc.test(s.src))return;if(rn.test(s.textContent||''))throw new ReferenceError(M);};
    trap(chain,cur=>{let v=cur;return{get(){chk();return v;},set(x){chk();v=x;}};});},
  aost(chain,needle){if(!chain)return;const t=P(needle);const chk=()=>{if(t(new Error().stack||''))throw new ReferenceError(M);};
    trap(chain,cur=>{let v=cur;return{get(){chk();return v;},set(x){chk();v=x;}};});},
  nowoif(needle){const t=P(needle);wrap(W,'open',(f,th,a)=>{if(t(String(a[0]==null?'':a[0])))return{closed:false,close(){this.closed=true;},focus(){},blur(){},postMessage(){},location:{href:''}};return Reflect.apply(f,th,a);});},
  rmnt(nn,needle){if(!nn)return;const rx=/^\/.+\/[a-z]*$/.test(nn)?R(nn):null,want=String(nn).toLowerCase(),rt=R(needle);
    const zap=n=>{if(!n||!n.nodeName)return;const name=n.nodeName.toLowerCase();if(!(rx?rx.test(name):name===want))return;if(!rt.test(n.textContent||''))return;
      if(n.nodeType===3||name==='script')n.textContent='';else if(n.remove)n.remove();};
    const scan=()=>{if(!document.documentElement)return;const it=document.createTreeWalker(document.documentElement,5);let n;while((n=it.nextNode()))zap(n);};
    scan();new MutationObserver(ms=>{for(const m of ms)for(const n of m.addedNodes){zap(n);if(n.nodeType===3)zap(n.parentNode);}}).observe(document,{childList:true,subtree:true});},
  nostif(n,d){timer('setTimeout',n,d);},
  nosiif(n,d){timer('setInterval',n,d);},
  'nano-stb'(n,d,b){boost('setTimeout',n,d,b);},
  'nano-sib'(n,d,b){boost('setInterval',n,d,b);},
  aeld(type,pat){if(!type&&!pat)return;const tt=P(type),tp=P(pat);
    wrap(EventTarget.prototype,'addEventListener',(f,th,a)=>{let s='';try{const h=a[1];s=typeof h==='function'?String(h):h&&typeof h.handleEvent==='function'?String(h.handleEvent):String(h);}catch(e){}
      if(tt(String(a[0]))&&tp(s))return;return Reflect.apply(f,th,a);});},
  'no-fetch-if'(p,body){if(!p)return;const pp=props(p);
    wrap(W,'fetch',(f,th,a)=>{if(!mt(pp,freq(a)))return Reflect.apply(f,th,a);const txt=body==='emptyObj'?'{}':body==='emptyArr'?'[]':'';
      return Promise.resolve(new Response(txt,{status:200,statusText:'OK',headers:{'Content-Type':txt?'application/json':'text/plain'}}));});},
  'no-xhr-if'(p,dir){if(!p)return;const pp=props(p),X=XMLHttpRequest.prototype,oo=X.open,os=X.send;
    X.open=function(m,u){try{this.__lwBlock=mt(pp,{method:String(m),url:String(u)});this.__lwUrl=String(u);}catch(e){}return oo.apply(this,arguments);};
    X.send=function(){if(!this.__lwBlock)return os.apply(this,arguments);const x=this,txt=dir==='true'?'true':'';
      const def=(k,v)=>{try{Object.defineProperty(x,k,{configurable:true,get:()=>v});}catch(e){}};
      setTimeout(()=>{def('readyState',4);def('status',200);def('statusText','OK');def('responseURL',x.__lwUrl||'');def('responseText',txt);def('response',x.responseType==='json'?null:txt);
        for(const ev of['readystatechange','load','loadend'])x.dispatchEvent(ev==='readystatechange'?new Event(ev):new ProgressEvent(ev));},1);};},
  'json-prune'(pp,np){if(!pp)return;wrap(JSON,'parse',(f,th,a)=>prune(Reflect.apply(f,th,a),pp,np));
    wrap(Response.prototype,'json',(f,th,a)=>Reflect.apply(f,th,a).then(o=>prune(o,pp,np)));},
  'json-prune-fetch-response'(pp,np,...ex){if(!pp)return;const o=kv(ex),pm=o.propsToMatch?props(o.propsToMatch):null;
    wrap(W,'fetch',(f,th,a)=>{const pr=Reflect.apply(f,th,a);if(pm&&!mt(pm,freq(a)))return pr;
      return pr.then(r=>r.clone().text().then(t=>{let j;try{j=JP(t);}catch(e){return r;}prune(j,pp,np);
        const n=new Response(JS(j),{status:r.status,statusText:r.statusText,headers:r.headers});
        try{Object.defineProperties(n,{url:{value:r.url},type:{value:r.type},redirected:{value:r.redirected}});}catch(e){}return n;}).catch(()=>r));});},
  'json-prune-xhr-response'(pp,np,...ex){if(!pp)return;const o=kv(ex),pm=o.propsToMatch?props(o.propsToMatch):null,X=XMLHttpRequest.prototype,oo=X.open;
    const gR=Object.getOwnPropertyDescriptor(X,'response').get,gT=Object.getOwnPropertyDescriptor(X,'responseText').get;
    X.open=function(m,u){try{if(!pm||mt(pm,{method:String(m),url:String(u)})){const x=this;let done=false,val;
      const fix=()=>{if(x.readyState!==4)return undefined;if(done)return val;done=true;val=gR.call(x);
        if(typeof val==='string'){try{val=JS(prune(JP(val),pp,np));}catch(e){}}else if(val&&typeof val==='object')prune(val,pp,np);return val;};
      Object.defineProperty(x,'response',{configurable:true,get(){const v=fix();return v===undefined?gR.call(x):v;}});
      Object.defineProperty(x,'responseText',{configurable:true,get(){const v=fix();return typeof v==='string'?v:gT.call(x);}});}}catch(e){}
      return oo.apply(this,arguments);};},
  'noeval-if'(n){const t=P(n);wrap(W,'eval',(f,th,a)=>{if(t(String(a[0])))return;return Reflect.apply(f,th,a);});},
  noeval(){wrap(W,'eval',()=>undefined);},
  ra(at,sel,beh){if(!at)return;const A=String(at).split(/\s*\|\s*/).filter(Boolean);const s=sel||A.map(a=>'['+CSS.escape(a)+']').join(',');
    ready(beh,()=>{try{for(const e of document.querySelectorAll(s))for(const a of A)if(e.hasAttribute(a))e.removeAttribute(a);}catch(e){}});},
  rc(cl,sel,beh){if(!cl)return;const A=String(cl).split(/\s*\|\s*/).filter(Boolean);const s=sel||A.map(c=>'.'+CSS.escape(c)).join(',');
    ready(beh,()=>{try{for(const e of document.querySelectorAll(s))for(const c of A)e.classList.remove(c);}catch(e){}});},
  'set-local-storage-item'(k,v){store('localStorage',k,v);},
  'set-session-storage-item'(k,v){store('sessionStorage',k,v);},
  'remove-cookie'(n){const t=P(n);const run=()=>{try{for(const c of document.cookie.split(';')){const k=c.split('=')[0].trim();if(!k||!t(k))continue;
      const ex='=;expires=Thu, 01 Jan 1970 00:00:00 GMT;path=/',hs=location.hostname;document.cookie=k+ex;document.cookie=k+ex+';domain='+hs;document.cookie=k+ex+';domain=.'+hs.split('.').slice(-2).join('.');}}catch(e){}};
    run();W.addEventListener('beforeunload',run);document.addEventListener('visibilitychange',run);},
};
const A={'set-constant':'set','abort-on-property-read':'aopr','abort-on-property-write':'aopw','abort-current-script':'acs','abort-current-inline-script':'acs',acis:'acs',
  'abort-on-stack-trace':'aost','no-window-open-if':'nowoif','window.open-defuser':'nowoif','prevent-window-open':'nowoif','remove-node-text':'rmnt',
  'no-setTimeout-if':'nostif','setTimeout-defuser':'nostif','prevent-setTimeout':'nostif','no-setInterval-if':'nosiif','setInterval-defuser':'nosiif','prevent-setInterval':'nosiif',
  'adjust-setTimeout':'nano-stb','nano-setTimeout-booster':'nano-stb','adjust-setInterval':'nano-sib','nano-setInterval-booster':'nano-sib',
  'addEventListener-defuser':'aeld','prevent-addEventListener':'aeld','prevent-fetch':'no-fetch-if','prevent-xhr':'no-xhr-if',
  'prevent-eval-if':'noeval-if','silent-noeval':'noeval','remove-attr':'ra','remove-class':'rc','cookie-remover':'remove-cookie'};
const xs=new Set(X),seen=new Set();
for(const o of C){if(xs.has(o)||seen.has(o))continue;seen.add(o);const a=call(o),f=L[A[a[0]]||a[0]];if(f)try{f(...a.slice(1));}catch(e){}}
})();