(()=>{if(!/(^|\.)youtube\.com$/.test(location.hostname))return;
const K=['adPlacements','playerAds','adSlots','adBreakHeartbeatParams'];
const prune=o=>{try{if(o&&typeof o==='object'){for(const k of K)if(k in o)delete o[k];
  if(o.playerResponse&&typeof o.playerResponse==='object')for(const k of K)delete o.playerResponse[k];}}catch(e){}return o;};
const jp=JSON.parse;JSON.parse=function(){return prune(jp.apply(this,arguments));};
const rj=Response.prototype.json;Response.prototype.json=function(){return rj.apply(this,arguments).then(prune);};
let v;try{Object.defineProperty(window,'ytInitialPlayerResponse',{configurable:true,get(){return v},set(x){v=prune(x)}});}catch(e){}
})();