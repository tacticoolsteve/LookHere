// Uses the pinned Vencord dev dependency with an isolated, headless Chromium profile.
import { build } from "esbuild";
import { createRequire } from "node:module";
import { readFileSync } from "node:fs";
import { pathToFileURL } from "node:url";
import { resolve } from "node:path";
const require = createRequire(resolve(".vencord-ref/package.json"));
const {launch} = await import(pathToFileURL(require.resolve("puppeteer-core")));
const result = await build({
    stdin: { contents: 'import {hostLayer,overlayEngine as engine} from "./plugin/overlayDom"; import {pointerInput as input} from "./plugin/pointerInput"; import {hostStore,remoteStore as store} from "./plugin/remote"; Object.assign(window,{engine,input,store,hostLayer,hostStore});', resolveDir:process.cwd() },
    bundle:true, write:false, plugins:[{name:"discord-fixture",setup(b){
        b.onResolve({filter:/^(@webpack\/common|\.\/settings|\.\/viewer)$/},args=>({path:args.path,namespace:"mock"}));
        b.onLoad({filter:/.*/,namespace:"mock"},()=>({contents:
            'export const PopoutWindowStore={getWindowKeys:()=>window.popup?["CALL"]:[],getWindow:()=>window.popup}, settings={store:{holdHotkey:"ShiftLeft",showNames:true,scale:1}},viewerManager={sendPointer:(x,y)=>window.sent.push([x,y]),sendHide:()=>window.sent.push("hide")};'
        }));
    }}]
});
const browser=await launch({headless:true,executablePath:process.env.CHROME_PATH || "C:/Program Files/Google/Chrome/Application/chrome.exe",args:["--autoplay-policy=no-user-gesture-required"]});
try {
    const page=await browser.newPage();
    await page.setViewport({width:1200,height:900,deviceScaleFactor:1.5});
    await page.addStyleTag({content:readFileSync("plugin/styles.css","utf8")});
    await page.addScriptTag({content:result.outputFiles[0].text});
    await page.evaluate(async()=>{
        const sleep=ms=>new Promise(r=>setTimeout(r,ms));
        function check(ok,msg){if(!ok)throw Error(msg+" "+JSON.stringify(sent));}
        window.sent=[];
        async function makeVideo(doc){
            const canvas=doc.createElement("canvas");
            canvas.width=1280;canvas.height=720;
            const tile=doc.createElement("div");
            tile.dataset.seleniumVideoTile="123";
            tile.style.cssText="position:absolute;top:20px;left:50px;width:800px;height:800px;";
            doc.body.append(tile);
            const v=doc.createElement("video");
            tile.append(v);
            v.style.cssText="width:100%;height:100%;object-fit:contain";
            v.muted=true;
            v.srcObject=canvas.captureStream();
            canvas.getContext("2d").fillRect(0,0,1280,720);
            await v.play();
            return v;
        }
        const v=await makeVideo(document);
        engine.setActions({inputWindow:w=>input.useWindow(w)});
        engine.start();
        input.start();
        input.updateViewerState({active:true,canPoint:true,denySeq:0,config:{}});
        engine.setContext("123");
        const move=(w,x,y)=>w.dispatchEvent(new w.PointerEvent("pointermove",{clientX:x,clientY:y}));
        const key=(w,down)=>w.dispatchEvent(new w.KeyboardEvent(down?"keydown":"keyup",{code:"ShiftLeft"}));
        const own=await makeVideo(document);
        own.parentElement.dataset.seleniumVideoTile="456";
        own.parentElement.style.left="870px";
        own.parentElement.style.width="300px";
        hostLayer.start();
        hostLayer.setContext("456",true);
        hostStore.updatePointer("mine",.5,.5,Date.now());
        await sleep(90);
        check(own.parentElement.querySelector(".lh-pointer") && !v.parentElement.querySelector(".lh-pointer"),"host isolation");
        move(window,950,420);key(window,true);
        check(!sent.length,"do not point at own preview");
        key(window,false);
        move(window,450,30);key(window,true);
        check(!sent.length,"letterbox");
        move(window,450,420);
        await sleep(80);
        check(sent[0]?.[0]===.5 && sent[0][1]===.5,"center");
        key(window,false);
        check(sent.at(-1)==="hide","key release");
        v.parentElement.style.height="300px";
        await sleep(120);
        check(engine.normalizeClientPoint(60,170)===null,"pillarbox after resize");
        store.updatePointer("a",.5,.5,Date.now());
        store.updatePointer("b",.25,.25,Date.now());
        await sleep(90);
        hostLayer.stop();
        own.parentElement.remove();
        const pointers=document.querySelectorAll(".lh-pointer");
        check(pointers.length===2 && Math.abs(pointers[0].getBoundingClientRect().left-450)<1,"two pointers");
        v.style.objectFit="cover";
        window.dispatchEvent(new Event("resize"));
        await sleep(90);
        check(engine.normalizeClientPoint(450,335)===null,"cropped edge");
        v.remove();
        const iframe=document.createElement("iframe");
        iframe.width="900";iframe.height="850";document.body.append(iframe);
        window.popup=iframe.contentWindow;
        popup.document.head.append(document.querySelector("style").cloneNode(true));
        await makeVideo(popup.document);
        window.postMessage({discordPopoutEvent:{type:"loaded"}},"*");
        await sleep(350);
        window.requestAnimationFrame=()=>{throw Error("Main document should not drive the pop-out");};
        store.updatePointer("a",.25,.25,Date.now());
        await sleep(90);
        check(popup.document.querySelector(".lh-pointer"),"pop-out render");
        move(popup,250,420);key(popup,true);
        await sleep(100);
        check(sent.at(-1)?.[0]===.25,"second document input");
        key(popup,false);
        check(sent.at(-1)==="hide","pop-out release");
        input.stop();
        engine.stop();
        check(!popup.document.querySelector(".lh-layer"),"pop-out cleanup");
    });
    console.log("PASS Chromium video, 150% scale, bars, resize, cover, two pointers, Shift, second document, cleanup");
} finally { await browser.close(); }
