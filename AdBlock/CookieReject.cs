using System.Text.Json;

namespace LightWeb.AdBlock;

/// <summary>
/// Rifiuto automatico dei banner dei cookie: cerca il pulsante "Rifiuta" dei gestori più diffusi
/// (OneTrust, Cookiebot, Didomi, iubenda, Quantcast, Usercentrics, Sourcepoint, Google…) e, se non lo trova,
/// un pulsante con un testo come "Rifiuta tutto" / "Solo necessari" dentro un riquadro dei cookie.
/// Funziona anche nei riquadri incorporati (iframe) usati da alcuni gestori.
/// </summary>
public static class CookieReject
{
    public static string BuildScript(IEnumerable<string> disabledSites) =>
        Template.Replace("__OFF__", JsonSerializer.Serialize(disabledSites.Select(s => s.ToLowerInvariant())));

    const string Template = """
        (()=>{try{
        const OFF=__OFF__;
        const top=(()=>{try{if(window===window.top)return location.hostname;const a=location.ancestorOrigins;return a&&a.length?new URL(a[a.length-1]).hostname:location.hostname;}catch(e){return location.hostname;}})().toLowerCase();
        if(!top||top==='lightweb.newtab')return;
        for(let p=top;;){if(OFF.includes(p))return;const i=p.indexOf('.');if(i<0)break;p=p.slice(i+1);}
        const SEL=['#onetrust-reject-all-handler','.ot-pc-refuse-all-handler','#CybotCookiebotDialogBodyButtonDecline',
         '#CybotCookiebotDialogBodyLevelButtonLevelOptinDeclineAll','#didomi-notice-disagree-button','.didomi-continue-without-agreeing',
         '.iubenda-cs-reject-btn','#uc-btn-deny-banner','[data-testid="uc-deny-all-button"]','.cmplz-btn.cmplz-deny','.cky-btn-reject',
         '#cookie_action_close_header_reject','.cc-btn.cc-deny','.sp_choice_type_13','.fc-cta-do-not-consent','.cmpboxbtnno',
         '[data-cookiefirst-action="reject"]','#tarteaucitronAllDenied2','.cm-btn-decline','.osano-cm-denyAll','#axeptio_btn_dismiss',
         '.t-declineAllButton','._brlbs-refuse-btn','#truste-consent-required','.qc-cmp2-summary-buttons button[mode="secondary"]',
         'button[aria-label="Rifiuta tutto"]','button[aria-label="Reject all"]','button[aria-label="Alle ablehnen"]','button[aria-label="Tout refuser"]'];
        const TXT=/^(rifiuta( tutt[io]| i cookie| cookie)?|rifiuto|non accetto|nega( tutto)?|continua senza accettare|accetta (solo )?(i )?(cookie )?(necessari|essenziali|tecnici)|solo (i )?(cookie )?(necessari|essenziali|tecnici)|usa solo (i )?cookie (necessari|tecnici)|reject( all)?( cookies)?|decline( all)?( cookies)?|deny( all)?|refuse( all)?|i do not accept|only (necessary|essential)( cookies)?|(use )?necessary cookies only|continue without accepting|ablehnen|alle ablehnen|nur notwendige( cookies)?|tout refuser|refuser|continuer sans accepter|rechazar( todo)?|rejeitar( tudo)?)$/i;
        const BOX=/cookie|consent|gdpr|privacy|cmp|didomi|onetrust|iubenda|truste|qc-cmp|sp_message|cc-window|banner|notice/i;
        const inFrame=window!==window.top,frameIsCmp=inFrame&&BOX.test(location.hostname+location.pathname);
        const done=new WeakSet();let clicks=0;
        const visible=el=>{const r=el.getBoundingClientRect();if(r.width<2||r.height<2)return false;const s=getComputedStyle(el);return s.visibility!=='hidden'&&s.display!=='none'&&+s.opacity>0.05;};
        const inBox=el=>{for(let n=el,i=0;n&&i<12;i++){if(n.nodeType===1){const id=(n.id||'')+' '+(typeof n.className==='string'?n.className:'')+' '+(n.getAttribute('aria-label')||'');if(BOX.test(id))return true;
          if(i>0&&n!==document.body){const p=getComputedStyle(n).position;if((p==='fixed'||p==='sticky')&&/cookie|consent/i.test(n.innerText||''))return true;}}
          n=n.parentNode instanceof ShadowRoot?n.parentNode.host:n.parentNode;}return false;};
        const click=el=>{if(done.has(el)||!visible(el))return false;done.add(el);clicks++;el.click();return true;};
        const roots=()=>{const r=[document];for(const h of document.querySelectorAll('#usercentrics-root,#usercentrics-cmp-ui,aside[id*="consent"],div[id*="cookie"]'))if(h.shadowRoot)r.push(h.shadowRoot);return r;};
        const scan=()=>{if(clicks>=2||!document.body)return;
          for(const root of roots()){
            for(const s of SEL){const el=root.querySelector(s);if(el&&click(el))return;}
            for(const el of root.querySelectorAll('button,a,[role="button"],input[type="button"],input[type="submit"]')){
              const t=(el.innerText||el.value||el.getAttribute('aria-label')||'').replace(/\s+/g,' ').trim();
              if(!t||t.length>45||!TXT.test(t))continue;
              if((frameIsCmp||inBox(el))&&click(el))return;}}};
        let pending=0;const later=()=>{if(pending)return;pending=setTimeout(()=>{pending=0;scan();},250);};
        const start=()=>{scan();const mo=new MutationObserver(later);mo.observe(document.documentElement,{childList:true,subtree:true,attributes:true,attributeFilter:['class','style']});
          setTimeout(()=>mo.disconnect(),20000);};
        if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',start);else start();
        }catch(e){}})();
        """;
}
