"""Check real computed foreground/background pairs in core UI, not CSS declarations."""
def assert_contrast(page, selectors, minimum=4.5):
    failures = page.evaluate("""({selectors,minimum}) => {
      function rgba(value) {
        const n=value.match(/[\\d.]+/g);
        return n&&n.length>=3 ? [Number(n[0]),Number(n[1]),Number(n[2]),n.length>3?Number(n[3]):1] : null;
      }
      function over(f,b) {return [0,1,2].map(i=>f[i]*f[3]+b[i]*(1-f[3])).concat(1);}
      function lum(a){return a.slice(0,3).map(v=>v/255).map(v=>v<=.04045?v/12.92:((v+.055)/1.055)**2.4).reduce((s,v,i)=>s+v*[.2126,.7152,.0722][i],0);}
      const failures=[];
      for(const selector of selectors) for(const el of document.querySelectorAll(selector)){
        const s=getComputedStyle(el),r=el.getBoundingClientRect();
        if(!r.width||!r.height||s.visibility==='hidden'||s.display==='none'||el.closest('[hidden],[aria-hidden=true]'))continue;
        if(el.matches(':disabled'))continue;
        const fg=rgba(s.color); if(!fg)continue;
        const layers=[];let unsupported=false;
        for(let x=el;x;x=x.parentElement){
          const c=getComputedStyle(x),bg=rgba(c.backgroundColor);
          if(c.backgroundImage!=='none'){unsupported=true;break;}
          if(bg&&bg[3]>0)layers.push(bg);
          if(bg&&bg[3]===1)break;
        }
        if(unsupported)continue;
        let bg=[255,255,255,1];for(const layer of layers.reverse())bg=over(layer,bg);
        const actual=over(fg,bg),l1=lum(actual),l2=lum(bg);
        const ratio=(Math.max(l1,l2)+.05)/(Math.min(l1,l2)+.05);
        if(ratio+0.001<minimum)failures.push({selector,text:(el.innerText||el.getAttribute('aria-label')||'').trim().slice(0,70),foreground:s.color,background:bg.slice(0,3),ratio:Number(ratio.toFixed(2))});
      }
      return failures;
    }""", {"selectors":selectors,"minimum":minimum})
    assert not failures, f"Text contrast below {minimum}: {failures[:20]}"
