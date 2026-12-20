// Trimmed shape of Discord's self-stream context menu module (module 600125 in the Dec 2026 bundle).
// It keeps the unique "stream-settings-audio-enable" string and both Fragment return branches
// so the LookHere patch regexes can be tested without launching Discord.
600125(e,t,n){
    "use strict";
    n.d(t,{E:()=>k});
    function k(e){
        let{stream:t,handleGoLive:k,showReportOption:F=!1,disableChangeWindows:B=!1,minimal:V=!1}=e;
        let ec=S.isPlatformEmbedded?(0,i.jsx)(s.Dr,{id:"stream-settings",label:"Stream Settings",children:Z}):null,
            eu=et?(0,i.jsx)(s.sL,{id:"stream-settings-audio-enable",label:"Soundshare",checked:X,action:ed}):null,
            e_=null,
            eE=null,
            ef=(0,i.jsx)(s.Dr,{id:"stop-streaming",color:"danger",label:"Stop Streaming",action:()=>(0,E.A)(t)}),
            eA=null;
        return V?(0,i.jsxs)(i.Fragment,{children:[ef,eE,ec,eu,e_,eA]}):(0,i.jsxs)(i.Fragment,{children:[ec,F?ee:null,eu,e_,eE,ef,eA]})
    }
}
