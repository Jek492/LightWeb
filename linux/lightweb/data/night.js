(()=>{if(window!==window.top||location.hostname==='lightweb.newtab')return;
const ID='__lw_night';
const CSS='html{filter:invert(.9) hue-rotate(180deg)!important;background:#fff!important}'+
  'img,video,picture,canvas,embed,object,iframe,svg image,[style*="background-image"]{filter:invert(1) hue-rotate(180deg)!important}';
const lum=el=>{for(;el;el=el.parentElement){const m=getComputedStyle(el).backgroundColor.match(/[\d.]+/g);
  if(m&&m.length>=3&&!(m.length>3&&+m[3]<.1))return .299*m[0]+.587*m[1]+.114*m[2];}return null;};
const check=()=>{if(!document.documentElement||document.getElementById(ID))return;
  const cs=getComputedStyle(document.documentElement).colorScheme||'';
  let l=lum(document.elementFromPoint(innerWidth/2,Math.min(innerHeight/2,320)));
  if(l===null)l=lum(document.body);
  if(l===null)l=cs.includes('dark')?0:255;
  if(l>140){const s=document.createElement('style');s.id=ID;s.textContent=CSS;document.documentElement.appendChild(s);}};
if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',check);else check();
addEventListener('load',()=>setTimeout(check,400));
})();