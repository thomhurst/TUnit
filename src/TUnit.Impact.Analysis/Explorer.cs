using System.Text.Json;

namespace TUnit.ImpactAnalysis;

internal static class Explorer
{
    internal static string Render(ProjectInfo[] scope, Selection[] selected, Runner runner,
        IEnumerable<ValidationRun> history, Repository repository)
    {
        var reasons = selected.ToDictionary(s => s.Project, s => s.Reason, Repository.PathsComparer);
        var data = new
        {
            baseline = repository.MergeBase,
            changes = repository.Changes,
            projects = scope.Where(p => p.IsTest).Select(p => new
            {
                path = p.Path,
                reason = reasons.GetValueOrDefault(p.Path),
                included = runner.Included.GetValueOrDefault(p.Path),
                excluded = runner.Excluded.GetValueOrDefault(p.Path)
            }),
            runs = history.Take(100)
        };

        // Keep the default JSON encoder. Paths, names and reasons are untrusted text.
        return """
            <!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width">
            <title>TUnit Impact · Selection</title>
            <style>
            body{margin:auto;padding:3vw;max-width:72rem;background:#f4f6fa;color:#162942;font:16px/1.55 system-ui}
            h1,h2{letter-spacing:-.04em;margin-bottom:.5rem}small{color:#526479}h1 span{color:#007969}
            article,details,select,input{padding:.8rem;border:1px solid #d9e0ec;border-radius:.55rem;background:white;margin:.45rem 0}
            input,select{font:inherit;max-width:90%}input{width:30rem}summary{cursor:pointer;font-weight:600}
            details{overflow-wrap:anywhere}details[open] summary{margin-bottom:.7rem}
            .yes{border-left:5px solid #008372}.no{border-left:5px solid #9daec6}.bad{border-left:5px solid #bd4136}
            p{margin:.35rem 0}meter{width:100%;height:1rem}code{overflow-wrap:anywhere}section{margin-top:2rem}
            </style>
            <h1>TUnit <span>Impact</span></h1><small id="base"></small>
            <details><summary id="files"></summary><div id="changes"></div></details>
            <section><h2>Test selection</h2>
            <input type="search" id="query" aria-label="Search" placeholder="Filter by project, test ID or reason">
            <select id="filter" aria-label="Show"><option value="">All tests</option><option value="yes">Selected</option>
            <option value="no">Excluded</option></select>
            <p id="stats"></p><div id="plan"></div></section>
            <section><h2>Shadow history</h2><article id="summary"></article><div id="history"></div></section>
            <script>
            const data =
            """ + JsonSerializer.Serialize(data, JsonSerializerOptions.Web) + ";" + """
            const get=id=>document.getElementById(id);
            function add(parent,tag,text,cls=''){const n=document.createElement(tag);n.textContent=text;n.className=cls;parent.append(n);return n}
            get('base').textContent='Experimental beta · Merge base '+data.baseline.slice(0,12);
            get('files').textContent=data.changes.length+' changed files';
            for(const file of data.changes)add(get('changes'),'p',file);
            function show(){
              const term=get('query').value.toLowerCase(),filter=get('filter').value;
              get('plan').replaceChildren();let count=0;
              for(const p of data.projects){
                const rows=[...Object.entries(p.included??{}).map(([id,r])=>[id,r,'yes']),
                  ...(p.excluded??[]).map(id=>[id,'Excluded by selection','no'])];
                if(!p.included)rows.push(['Project scope',p.reason??'No matching dependency',p.reason?'yes':'no']);
                const found=rows.filter(([id,r,s])=>(!filter||s===filter)&&[p.path,id,r].join(' ').toLowerCase().includes(term));
                if(!found.length)continue;
                count++;
                const box=add(get('plan'),'details','',p.reason?'yes':'no');
                add(box,'summary',p.path+' · '+(p.reason??'Excluded'));box.open=!!term;
                for(const [id,r,s] of found){const row=add(box,'article','',s);add(row,'code',id);add(row,'p',r)}
              }
              get('stats').textContent=count+' matching projects · '+data.projects.filter(p=>p.reason).length+' selected overall';
            }
            get('query').oninput=show;get('filter').onchange=show;show();
            const valid=data.runs.filter(r=>r.complete),sum=f=>valid.reduce((total,r)=>total+f(r),0);
            get('summary').textContent=valid.length+' complete runs of '+data.runs.length+' · '+sum(r=>r.missed.length)+
              ' missed failures of '+sum(r=>r.failures)+' · '+(sum(r=>r.avoidableTestMs)/1000).toFixed(2)+'s avoidable test time';
            for(const r of data.runs){
              const box=add(get('history'),'details','',r.complete&&!r.missed.length?'yes':'bad');
              add(box,'summary',new Date(r.timestamp).toLocaleString()+' · '+r.mode+' · '+(r.complete?r.selected+' of '+r.tests+' selected':'Incomplete')+' · '+r.missed.length+' missed');
              const bar=add(box,'meter','');bar.max=Math.max(1,r.tests);bar.value=r.selected;bar.setAttribute('aria-label','Tests selected');
              add(box,'p',r.baseline.slice(0,12)+' · '+r.failures+' failures · '+(r.avoidableTestMs/1000).toFixed(2)+'s avoidable test time');
              for(const id of r.missed)add(box,'p','Missed '+id);
              for(const path of r.changes)add(box,'p',path);
            }
            </script></html>
            """;
    }
}
