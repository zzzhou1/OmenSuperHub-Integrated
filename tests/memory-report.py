"""Offline report for ObservePreview and MemoryProbe; reads only the run folder."""
from pathlib import Path
import csv, sys, json, statistics as st
from datetime import datetime
from collections import Counter
root=Path(sys.argv[1]).resolve()
if not (root.parent==Path(__file__).resolve().parent and root.name.startswith("memory-")):
    raise ValueError("invalid run directory")
def load(name):
    with (root/(name+".csv")).open(encoding="utf-8-sig") as f:
        rows=list(csv.DictReader(f))
    for r in rows:
        for k,v in r.items():
            if k not in ("Time","Responding"):
                r[k]=float(v)
        r['minute']=round(r['Seconds']/60,2)
        for x in ('PrivateBytes','ManagedBytes','ManagedBefore','WorkingBytes','ReaderPrivate'):
            if x in r:r[x]=round(r[x]/1048576,5)
    return rows
p=load("preview")
s=load("probe")
g=[r for r in s if r['FullGC']]
def med(a):return round(st.median(a),4) if a else None
def summary(a,fields):
    after=[r for r in a if r["Seconds"]>=600]
    early=[r for r in after if r["Seconds"]<1200]
    last=[r for r in after if r["Seconds"]>=3000]
    res={}
    for k in fields:
        series=[r[k] for r in after]
        # Median of pairwise slopes for per-minute medians, expressed per hour.
        buckets={}
        for r in after:buckets.setdefault(int(r['Seconds']//60),[]).append(r[k])
        pts=[(t,med(vals)) for t,vals in sorted(buckets.items())]
        slopes=[60*(y2-y1)/(t2-t1) for i,(t1,y1) in enumerate(pts) for t2,y2 in pts[i+1:]]
        res[k]=dict(first=med([r[k] for r in early]),last=med([r[k] for r in last]),
            min=min(series,default=None),max=max(series,default=None),end=a[-1][k],rate=med(slopes))
    return res
shared=['PrivateBytes','Handles','GDI','UserObjects','Threads']
stats={'preview':summary(p,shared),'simulation':summary(g,shared+['ManagedBytes','Survivors','ReaderPrivate','ReaderHandles'])}
for name,data in [('preview',p),('probe',s)]:
    stats[name+'_checks']=dict(samples=len(data),start=data[0]['Time'],end=data[-1]['Time'],seconds=data[-1]['Seconds'],
        gap=round(max(b['Seconds']-a['Seconds'] for a,b in zip(data,data[1:])),2),
        cpu_seconds=data[-1]['CPUSeconds'],done=(root/(name+'.done')).exists(),
        errors=(root/(name+'.err')).stat().st_size)
stats['events']=dict(unresponsive=sum(r['Responding']!='True' for r in p),gc=len(g),max_survivors=max(r['Survivors'] for r in g),
    max_age=max(r['Age'] for r in s),draws=int(s[-1]['Draws']),forms=int(s[-1]['Forms']),switches=int(s[-1]['Switches']))
counts=Counter()
for path in (root/'OmenMonitor'/'history').glob('*.csv'):
    with path.open(encoding='utf-8-sig') as f:
        for row in csv.DictReader(f):counts[row['preset']]+=1
stats['history']=dict(counts)
stress=[]
if (root/'stress'/'stress.done').exists():
    stress=load('stress/stress')
    stats['stress']=dict(checks=len(stress),draws=int(stress[-1]['Draws']),forms=int(stress[-1]['Forms']),
       switches=int(stress[-1]['Switches']),max_survivors=max(r['Survivors'] for r in stress),
       seconds=stress[-1]['Seconds'],end_bytes=stress[-1]['ManagedBytes'],end_private=stress[-1]['PrivateBytes'],
       last_rows=len(set(r['ManagedBytes'] for r in stress if r['Forms']>=stress[-1]['Forms']-400)))
(root/'summary.json').write_text(json.dumps(stats,indent=2),encoding='utf-8')
def series(a,key):return [[r['minute'],r[key]] for r in a]
plots=[
    ["进程私有内存","MiB","观察预热后的走势。模拟组包含测试工具本身，两组的绝对数值不能直接比较。",[
        ["只读预览",series(p,'PrivateBytes')],["模拟采集",series(s,'PrivateBytes')],["模拟数据源",series(s,'ReaderPrivate')]]],
    ["托管内存","MiB","每分钟回收前后的测量只针对模拟组。回收后的基线若持续上升，需要进一步排查对象引用。",[
        ["回收前",series(g,'ManagedBefore')],["回收后",series(g,'ManagedBytes')]]],
    ["已释放对象仍被引用的数量","个","用弱引用检查已关闭的历史窗口、历史数据、位图和已销毁的浮窗。只覆盖这些对象。",[
        ["完整回收后",series(g,'Survivors')]]],
    ["进程句柄","个","句柄包含线程、文件等系统资源。模拟组取每分钟完成回收后的值。",[
        ["只读预览",series(p,'Handles')],["模拟采集",series(g,'Handles')],["模拟数据源",series(g,'ReaderHandles')]]],
    ["绘图与窗口资源","个","GDI 涵盖画笔和位图等绘图对象，USER 涵盖窗口和菜单等对象。模拟组在关闭测试窗口后测量。",[
        ["预览 GDI",series(p,'GDI')],["模拟 GDI",series(g,'GDI')],["预览 USER",series(p,'UserObjects')],["模拟 USER",series(g,'UserObjects')]]],
]
if stress:
    plots.append(["高频开关历史窗口","MiB","这组单独加速，横轴为累计打开的窗口次数。每 25 次关闭窗口并完整回收一次。",[
        ["回收后的托管内存",[[int(r['Forms']),r['ManagedBytes']] for r in stress]]]])
complete=all(stats[x+'_checks']['done'] for x in ['preview','probe'])
page="""<!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>OSH · 内存观测</title><style>
*{box-sizing:border-box}body{background:#0e141e;color:#edf4ff;font:15px/1.65 'Microsoft YaHei UI',sans-serif;margin:0 auto;max-width:1080px;padding:32px 4%}h1{font-size:30px;margin:6px 0}h2{font-size:20px;margin:0}p{margin:5px 0 14px;color:#afc0d5}section{background:#171f2c;border:1px solid #293747;padding:20px;margin:18px 0;border-radius:12px}.hint{color:#65dfc2;letter-spacing:1px}.legend{display:flex;gap:20px;flex-wrap:wrap;font-variant-numeric:tabular-nums}.graph{width:100%;height:235px;display:block;margin-top:8px}small{color:#a6b7cb}.time{color:#c8d5e9}strong{font-size:20px;color:#65dfc2}footer{margin:18px 0;font-size:14px;color:#afc0d5}
</style><header class="hint">OMEN Super Hub · 隔离测试</header><h1>内存与资源观测</h1>
<p id="intro"></p><div id="totals"></div><p>前五张图按启动后的分钟对齐。高频测试按窗口次数显示。移动鼠标或拖动下方滑块查看数值。</p>
<label style="display:flex;gap:16px"><input style="flex:1;accent-color:#65dfc2" type="range" min="0" step="0.1" id="pick" aria-label="分钟"><output id="when"></output></label>
<main></main><footer>只读预览按正常节奏回收内存。模拟采集调用候选版的监控和存储代码，使用测试数据源，在屏幕外绘制，不接管硬件。测试未覆盖真机驱动、游戏全屏及睡眠唤醒。</footer>
<script>
const plots=__PLOTS__,stats=__STATS__,done=__DONE__,pick=document.getElementById('pick'),colors=['#65dfc2','#ffb87c','#91bcff','#de9df5'];
const end=Math.max(...plots[0][3].map(x=>x[1].at(-1)[0]));pick.max=end;pick.value=end;
const events=stats.events;
document.getElementById('intro').textContent=(done?'已完成':'阶段快照')+'　·　'+stats.preview_checks.start.slice(0,10)+'　·　只读预览 '+(stats.preview_checks.seconds/60).toFixed(1)+' 分钟　·　模拟采集 '+(stats.probe_checks.seconds/60).toFixed(1)+' 分钟';
document.getElementById('totals').textContent='绘制 '+events.draws+' 次　·　历史窗口 '+events.forms+' 次　·　完整回收检查 '+events.gc+' 次　·　残留对象峰值 '+events.max_survivors+' 个';
if(stats.stress){
 const q=stats.stress,tag=document.createElement('p');tag.textContent='独立高频测试　·　绘制 '+q.draws+' 次　·　历史窗口 '+q.forms+' 次　·　完整回收检查 '+q.checks+' 次　·　残留对象峰值 '+q.max_survivors+' 个';document.getElementById('totals').after(tag)
}
const charts=plots.map(([name,unit,desc,lines])=>{
 const el=document.createElement('section');el.innerHTML='<h2>'+name+' <small> / '+unit+'</small></h2><p>'+desc+'</p><div class="legend"></div><canvas class="graph"></canvas>';document.querySelector('main').append(el);
 const canvas=el.querySelector('canvas'), legend=el.querySelector('.legend');
 const accelerated=name.startsWith('高频'),extent=accelerated?stats.stress.forms:end;
 const all=lines.flatMap(l=>l[1].map(x=>x[1])),lo=Math.max(0,Math.min(...all)-1),hi=Math.max(...all)+1;
 canvas.onpointermove=e=>{pick.value=Math.max(0,Math.min(end,(e.offsetX-54)/(canvas.clientWidth-74)*end));update()};
 return t=>{
 const w=canvas.clientWidth,h=canvas.clientHeight,z=devicePixelRatio||1;canvas.width=w*z;canvas.height=h*z;const c=canvas.getContext('2d');c.scale(z,z);
 const X=a=>54+a/extent*(w-74),Y=b=>h-30-(b-lo)/(hi-lo)*(h-48);
 c.font='12px Segoe UI';c.fillStyle='#aabbd0';c.textAlign='right';
 for(let j=0;j<=4;j++){let b=lo+(hi-lo)*j/4;c.fillText(b.toFixed(unit==='MiB'||hi-lo<5?1:0),44,Y(b)+4);c.fillStyle='#2a374a';c.fillRect(54,Y(b),w-74,1);c.fillStyle='#aabbd0'}
 c.textAlign='center';for(let i=0;i<=5;i++)c.fillText((extent*i/5).toFixed(0),X(extent*i/5),h-6);
 if(accelerated)t=t*extent/end;c.fillStyle='#9eacc2';c.fillRect(X(t),18,1,h-48);
 legend.replaceChildren();
 lines.forEach(([key,points],i)=>{
 const col=colors[i], q=points.reduce((best,v)=>Math.abs(v[0]-t)<Math.abs(best[0]-t)?v:best);
 c.strokeStyle=col;c.lineWidth=1.8;c.beginPath();points.forEach(([a,b],j)=>j?c.lineTo(X(a),Y(b)):c.moveTo(X(a),Y(b)));c.stroke();
 c.fillStyle=col;c.beginPath();c.arc(X(q[0]),Y(q[1]),3,0,Math.PI*2);c.fill();
 const tag=document.createElement('span');tag.style.color=col;tag.textContent=(accelerated?q[0]+' 次　':'')+key+'　'+q[1].toFixed(unit==='MiB'?3:0);legend.append(tag);
 });};
});
function update(){const t=Number(pick.value);document.getElementById('when').textContent=t.toFixed(1)+' 分钟';charts.forEach(f=>f(t))}
pick.oninput=update;window.onresize=update;update();
</script></html>"""
page=page.replace('__PLOTS__',json.dumps(plots,ensure_ascii=False)).replace('__STATS__',json.dumps(stats)).replace('__DONE__',json.dumps(complete))
(root/'内存趋势.html').write_text(page,encoding='utf-8')
print(json.dumps(stats))

