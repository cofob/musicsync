#:property PublishAot=false
// From the repository root, run dotnet run --file Windows/CompareUI.cs
using System.Text.Json;
using System.Text.RegularExpressions;

const string mac = "Sources/MusicSyncApp/Views";
const string win = "Windows/App";
var swift = Directory.GetFiles(mac,"*.swift",SearchOption.AllDirectories)
    .ToDictionary(f => Path.GetRelativePath(mac,f).Replace('\\','/')[..^6],File.ReadAllLines);
var windows = Directory.GetFiles(win,"*.cs").ToDictionary(f => Path.GetFileNameWithoutExtension(f),File.ReadAllLines);
// Compare literal labels independently from the per-view behavior review.
// A translated, interpolated or symbol-only control may have no text match.
var labels = new Dictionary<string,List<(string File,int Line)>>(StringComparer.OrdinalIgnoreCase);
var literal = new Regex("\"([^\"\\\\]{2,100})\"");
foreach (var (file,lines) in windows.Where(p => p.Key != "Smoke" && !p.Key.StartsWith("Demo") && !p.Key.EndsWith("Test")))
    for (int i=0;i<lines.Length;i++)
        foreach (Match m in literal.Matches(lines[i]))
        {
            string key = m.Groups[1].Value.Trim();
            if (!labels.TryGetValue(key,out var found)) labels[key] = found = [];
            found.Add((file,i+1));
        }
var control = new Regex("""\b(Button|Text|Label|Toggle|Picker|Section|TextField|GroupBox|Slider|help|accessibilityLabel)\("([^"\\]{2,100})" """.TrimEnd());
var map = new Dictionary<string,object>();
var notes = new Dictionary<string,string>();
foreach (var entry in File.ReadLines("Windows/UI-map.txt").Where(s => s.Length > 0 && !s.StartsWith('#')))
{
    var fields = entry.Split('|');
    // The Mac projector page is present only in builds with the receiver host.
    if (fields[0] == "ProjectorSettingsView" && !swift.ContainsKey(fields[0])) continue;
    if (fields.Length != 4 || !swift.TryGetValue(fields[0],out var source)) throw new InvalidDataException(entry);
    var links = new List<object>();
    foreach (var target in fields[2].Split(' ',StringSplitOptions.RemoveEmptyEntries))
    {
        var parts = target.Split(':');
        var file = windows[parts[0]];
        string method = parts[1];
        var line = Array.FindIndex(file,s => Regex.IsMatch(s,@"^\s*(?:(?:public|static|async|private|internal|protected|override)\s+)*(?:(?!await\b|return\b|new\b)[\w<>?.,\[\]]+\s+|public\s+)"+Regex.Escape(method)+@"\("));
        if (line < 0) throw new InvalidDataException("Stale Windows method "+target);
        links.Add(new { file = parts[0], method, line = line+1 });
    }
    if (links.Count == 0 && fields[1] != "Missing") throw new InvalidDataException(entry);
    notes.Add(fields[0],fields[1]);
    var controls = new List<object>();
    for (int i=0;i<source.Length;i++)
    {
        if (source[i].TrimStart().StartsWith("//")) continue;
        foreach (Match m in control.Matches(source[i]))
        {
            string label = m.Groups[2].Value;
            var hits = labels.GetValueOrDefault(label.Trim()) ?? [];
            controls.Add(new { line = i+1, label, hits = hits.Select(h => new { file = h.File, line = h.Line }) });
        }
    }
    map.Add(fields[0],new { status = fields[1], note = fields[3], links, controls });
}
var missing = swift.Keys.Except(map.Keys).ToList();
if (missing.Count > 0) throw new InvalidDataException("Add mappings for "+string.Join(", ",missing));
Directory.CreateDirectory("build");
var summary = $"{swift.Count} Swift files · {swift.Values.Sum(lines => lines.Length):N0} lines · "+
    string.Join(" · ",notes.Values.GroupBy(s => s).Select(g => $"{g.Count()} {g.Key}"));
Console.WriteLine(summary);
// Default System.Text.Json escaping keeps embedded code out of HTML markup.
var payload = JsonSerializer.Serialize(new { swift, windows, map, summary });
File.WriteAllText("build/UI-comparison.html","""
<!doctype html><html lang="en"><meta charset="utf-8"><title>MusicSync · UI comparison</title>
<style>
*{box-sizing:border-box}body{margin:0;color:#242432;background:#f7f7fa;font:14px system-ui}
main{display:grid;grid-template-columns:260px minmax(0,1fr);height:100vh}
aside,section,article{display:flex;flex-direction:column;min-height:0;min-width:0}
aside{padding:16px 8px;gap:8px}section{padding:16px;gap:10px}h1{font-size:20px;margin:0}
nav,pre{overflow:auto}nav{flex:1}button,select,input{font:inherit;border:1px solid #dddde7;background:white;border-radius:7px;padding:7px}
button{cursor:pointer}nav button{display:block;width:100%;text-align:left;background:transparent;border:0;overflow-wrap:anywhere}
button:hover,button.active{background:#ffdfeb;color:#ad143d}
#columns{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:10px;min-height:0;flex:1}
pre{margin:6px 0;background:white;flex:1;padding:12px 0;font:13px/1.6 Consolas,monospace}
pre div{width:max-content;min-width:100%}pre b{display:inline-block;width:52px;color:#818197;text-align:right;padding-right:12px}
.pick{background:#ffe5ba}#links{display:flex;gap:6px;flex-wrap:wrap}#summary{color:#696979}
</style>
<main><aside><input id="query" placeholder="Find a view or code"><select id="state"><option>All views</option><option>Analog</option><option>Partial</option><option>Missing</option></select><nav></nav></aside>
<section><h1>MusicSync · UI comparison</h1><div id="summary"></div>
<div>Each view links to its Windows entry points. An analog uses native Windows behavior. Partial and missing views still need work. Line numbers refer to the source snapshot.</div>
<strong id="note"></strong><div id="links"></div>
<div><select id="control" aria-label="Swift label" style="max-width:60%"></select> <select id="hits" aria-label="Windows text matches"></select></div>
<div id="columns"><article><strong id="mac"></strong><pre id="left"></pre></article><article><strong id="win"></strong><pre id="right"></pre></article></div>
</section></main>
<script type="application/json" id="data">
""" + payload + """
</script><script>
const $=s=>document.querySelector(s),{swift,windows,map,summary}=JSON.parse($('#data').textContent)
$('#summary').textContent=summary
function button(parent,text,action){
 const b=document.createElement('button');b.textContent=text;b.onclick=action;parent.appendChild(b);return b
}
function showCode(pre,lines,line){
 pre.replaceChildren()
 lines.forEach((s,i)=>{const d=document.createElement('div'),b=document.createElement('b');b.textContent=i+1;d.append(b,s);pre.append(d)
 if(i+1===line)d.className='pick'})
 pre.scrollTop=Math.max(0,(line-4)*20.8);pre.scrollLeft=0
}
function openView(name,b){
 document.querySelectorAll('nav button').forEach(x=>x.classList.toggle('active',x===b))
 const {status,note,links,controls}=map[name];$('#note').textContent=status+' · '+note
 $('#mac').textContent=name+'.swift';$('#links').replaceChildren()
 const q=$('#query').value.toLowerCase();showCode($('#left'),swift[name],q?swift[name].findIndex(x=>x.toLowerCase().includes(q))+1:0)
 $('#win').textContent='No Windows view';$('#right').replaceChildren()
 links.forEach(({file,method,line})=>button($('#links'),method+'()',()=>{
 $('#win').textContent=file+'.cs · line '+line;showCode($('#right'),windows[file],line)}))
 $('#links button')?.click()
 const choices=$('#control'),hits=$('#hits')
 choices.replaceChildren(new Option('Inspect literal Swift labels ('+controls.length+')'))
 hits.replaceChildren(new Option('Matching text only'))
 for(const c of controls) choices.add(new Option(c.line+' · '+c.label+' ('+c.hits.length+')'))
 hits.onchange=()=>{
 const hit=controls[choices.selectedIndex-1]?.hits[hits.selectedIndex]
 if(hit){$('#win').textContent=hit.file+'.cs · line '+hit.line;showCode($('#right'),windows[hit.file],hit.line)}}
 choices.onchange=()=>{
 const item=controls[choices.selectedIndex-1];if(!item)return
 showCode($('#left'),swift[name],item.line);hits.replaceChildren()
 for(const h of item.hits)hits.add(new Option(h.file+'.cs · '+h.line))
 if(!item.hits.length){hits.add(new Option('No literal match'));$('#links button')?.click()}
 else hits.onchange()
 }
}
function list(){
 const q=$('#query').value.toLowerCase(),state=$('#state').value
 $('nav').replaceChildren()
 for(const name of Object.keys(map).sort()){
 if(state!=='All views'&&map[name].status!==state)continue
 if(q&&![name,map[name].note,...swift[name]].some(x=>x.toLowerCase().includes(q)))continue
 const b=button($('nav'),name,()=>openView(name,b))}
 if(!$('nav button')){$('nav').textContent='No matches';return}
 $('nav button').click()
}
$('#state').onchange=$('#query').oninput=list;list()
</script></html>
""");
