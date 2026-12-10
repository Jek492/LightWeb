namespace LightWeb;

/// <summary>
/// Script delle password (solo nel riquadro principale della pagina). Segnala a LightWeb quando si entra in un
/// campo di accesso (con la sua posizione) e quando si invia un modulo con una password.
/// Non riceve mai l'elenco degli account: il menu lo mostra LightWeb, fuori dalla pagina, e i campi vengono
/// compilati (con __lwPwFill) solo dopo un clic dell'utente su quel menu.
/// </summary>
static class PasswordScript
{
    public const string Script = """
        (()=>{if(window!==window.top||!window.chrome||!chrome.webview||location.protocol.indexOf('http')!==0)return;
        const post=m=>{try{chrome.webview.postMessage(Object.assign({lw:'pw'},m));}catch(e){}};
        const UT=new Set(['text','email','tel','']),HINT=/user|email|e-mail|login|account|identif|utente|nome|mail|phone|cell/i;
        const isPw=el=>el instanceof HTMLInputElement&&el.type==='password';
        const isText=el=>el instanceof HTMLInputElement&&UT.has(el.type);
        const vis=el=>!!(el.offsetWidth||el.offsetHeight||el.getClientRects().length)&&getComputedStyle(el).visibility!=='hidden';
        const scope=el=>(el&&el.form)||document;
        const pws=s=>[...s.querySelectorAll('input[type=password]')].filter(vis);
        const looksUser=el=>isText(el)&&(el.type==='email'||/username|email/.test(el.autocomplete||'')||
          HINT.test((el.name||'')+' '+(el.id||'')+' '+(el.placeholder||'')+' '+(el.getAttribute('aria-label')||'')));
        function userFor(pw){const s=scope(pw),ins=[...s.querySelectorAll('input')];
          const d=ins.find(i=>/\busername\b/.test(i.autocomplete||'')&&i!==pw);if(d&&(vis(d)||d.value))return d;
          let b=null;for(const i of ins){if(i===pw)break;if(isText(i)&&vis(i))b=i;}return b;}
        const isNew=pw=>/new-password/.test(pw.autocomplete||'')?true:/current-password/.test(pw.autocomplete||'')?false:pws(scope(pw)).length>=2;
        let last='';
        function capture(s){const p=pws(s).filter(x=>x.value);
          if(!p.length){const u=[...s.querySelectorAll('input')].filter(i=>vis(i)&&looksUser(i)&&i.value);
            if(u.length===1)post({t:'username',username:u[0].value.trim()});return;}
          let pw=p[0].value;if(p.length===2)pw=p[1].value;if(p.length>=3)pw=p[p.length-2].value;
          const uf=userFor(p[0]),user=uf?uf.value.trim():'',k=user+'\n'+pw;if(k===last)return;last=k;
          setTimeout(()=>{if(last===k)last='';},4000);post({t:'submit',username:user,password:pw});}
        let field=null,open=false,sel=false;
        Object.defineProperty(window,'__lwPwState',{value:(o,s)=>{open=!!o;sel=!!s;},configurable:false,writable:false});
        function setV(el,v){if(!el)return;el.focus();Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set.call(el,v);
          el.dispatchEvent(new Event('input',{bubbles:true}));el.dispatchEvent(new Event('change',{bubbles:true}));}
        Object.defineProperty(window,'__lwPwFill',{value:(user,pass,gen)=>{const el=field&&field.isConnected?field:document.activeElement;
          if(!(el instanceof HTMLInputElement))return false;
          if(gen){const f=pws(scope(el)),t=f.length>=3?f.slice(-2):f.filter(isNew);(t.length?t:[el]).forEach(x=>setV(x,pass));return true;}
          let p=null,u=null;if(isPw(el)){p=el;u=userFor(el);}else{u=el;const all=[...scope(el).querySelectorAll('input')];
            p=all.slice(all.indexOf(el)+1).find(i=>isPw(i)&&vis(i))||pws(scope(el))[0]||null;}
          if(u&&user)setV(u,user);if(p)setV(p,pass);(p||u).focus();return true;},configurable:false,writable:false});
        function report(el){const r=el.getBoundingClientRect();
          post({t:'focus',kind:isPw(el)?'pw':'user',isNew:isPw(el)&&isNew(el),x:r.left,y:r.top,w:r.width,h:r.height});}
        addEventListener('submit',e=>capture(e.target),true);
        addEventListener('click',e=>{const b=e.target instanceof Element&&e.target.closest('button, input[type=submit], input[type=image], [role=button]');
          if(!b)return;const l=(b.textContent||'')+' '+(b.getAttribute('aria-label')||'')+' '+(b.title||'')+' '+(b.className||'');
          if(/show|hide|mostra|nascondi|visib|reveal|eye|occhio|toggle/i.test(l)&&l.trim().length<80)return;capture(b.form||document);},true);
        addEventListener('focusin',e=>{const el=e.target;
          if(!(el instanceof HTMLInputElement)||el.readOnly||el.disabled)return;
          if(isPw(el)||(isText(el)&&(looksUser(el)||pws(scope(el)).length)&&!/off|one-time-code/.test(el.autocomplete||''))){field=el;report(el);}},true);
        addEventListener('focusout',e=>{if(e.target===field)post({t:'blur'});},true);
        addEventListener('mousedown',e=>{if(e.target===field&&!open)report(field);},true);
        addEventListener('keydown',e=>{if(e.target!==field){if(e.key==='Enter'&&e.target instanceof HTMLInputElement)capture(scope(e.target));return;}
          const k=e.key;
          if(open&&(k==='ArrowDown'||k==='ArrowUp')){e.preventDefault();post({t:'key',key:k});}
          else if(k==='Enter'&&open&&sel){e.preventDefault();e.stopImmediatePropagation();post({t:'key',key:k});}
          else if(k==='Escape'&&open){post({t:'key',key:k});}
          else if(k==='ArrowDown'&&!open){report(field);}
          else{if(open&&(k.length===1||k==='Backspace'))post({t:'typing'});if(k==='Enter')capture(scope(field));}},true);
        let raf=0;const moved=()=>{if(!open||!field||raf)return;raf=requestAnimationFrame(()=>{raf=0;if(field&&field.isConnected)report(field);});};
        addEventListener('scroll',moved,true);addEventListener('resize',moved);
        })();
        """;
}
