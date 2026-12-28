"""Render an offline, self-contained debrief. No server, imports or game artwork."""
import json
from private_destinations import PLACES, WAYPOINTS

PANEL = """
<section id=stage>
<canvas id=map width=1060 height=560 aria-label="Room landmarks and guest trails"></canvas>
<div id=caption></div>
<button id=back>−10 s</button> <button id=next>Next highlight</button>
<select id=speed aria-label="Playback speed"><option>1</option><option selected>4</option><option>12</option><option>30</option></select> × speed
<small id=quality></small></section>
<style>
#stage{border:1px solid #284361;padding:10px;border-radius:14px;background:#0d1e31}
#map{width:100%;display:block}#caption{min-height:44px;padding:8px;color:#ffd09e;overflow-wrap:anywhere}
#quality{display:block;margin:9px}#seek{box-sizing:border-box;width:99%}button{cursor:pointer}
</style>
"""

SCRIPT = """
const tracks=TRACKDATA, rooms=ROOMDATA, canvas=el('map'), c=canvas.getContext('2d');
const bounds=[Infinity,-Infinity,Infinity,-Infinity];
function include(x,y){
 bounds[0]=Math.min(bounds[0],x);bounds[1]=Math.max(bounds[1],x);
 bounds[2]=Math.min(bounds[2],y);bounds[3]=Math.max(bounds[3],y)
}
if(!skeld){
 for(const [,xy] of Object.values(rooms))include(...xy);
 for(const track of Object.values(tracks))for(const [,x,y] of track)include(x,y)
}
const [left,right,bottom,top]=bounds, zoom=Math.min(910/Math.max(10,right-left),435/Math.max(10,top-bottom));
const points=(x,y)=>skeld?[540+23*x,138-y*22]:[530+(x-(left+right)/2)*zoom,264-(y-(top+bottom)/2)*zoom];
const colors=['#75ebde','#ff8f8b','#f9d96b','#a7a1ff','#f6a1f0','#9ee269','#7bcbff'];
function lastAt(a,t){
 let i=0,j=a.length;
 while(i<j){const m=(i+j)>>1;if(a[m][0]<=t)i=m+1;else j=m}
 return i-1
}
const highlights=rows.filter(r=>['kill','sabotage','report','chat','vote','Plan'].includes(r[2]));
function scene(t){
 c.fillStyle='#0d1e31';c.fillRect(0,0,1060,560);
 c.strokeStyle='#233a53';c.lineWidth=1;
 for(let x=0;x<1060;x+=40){c.beginPath();c.moveTo(x,0);c.lineTo(x,560);c.stroke()}
 for(let y=0;y<560;y+=40){c.beginPath();c.moveTo(0,y);c.lineTo(1060,y);c.stroke()}
 c.lineWidth=16;c.lineJoin='round';c.strokeStyle='#1e3951';
 if(skeld)for(const path of [[4,11,13,7,1,6,2,10,4],[3,11],[2,12,8,5,9,14,1],[2,1],[8,9]]){
  c.beginPath();for(const k of path)c.lineTo(...points(...rooms[k][1]));c.stroke()
 }
 c.font='bold 17px system-ui';c.textAlign='center';
 const labels=[];
 for(const [name,xy] of Object.values(rooms)){
  const [x,y]=points(...xy);
  if(skeld){
   c.fillStyle='#203f57';c.fillRect(x-64,y-27,128,54);
   c.fillStyle='#c2d8ed';c.fillText(name,x,y+6,119)
  }else{
   c.fillStyle='#4f849c';c.beginPath();c.arc(x,y,5,0,2*Math.PI);c.fill();
   c.font='bold 13px system-ui';
   const w=Math.min(123,c.measureText(name).width+10);
   for(const dy of [-17,21,-36,40]){
    if(y+dy<14||y+dy>506||labels.some(([u,v,b])=>Math.abs(y+dy-v)<19&&Math.abs(x-u)<(w+b)/2))continue;
    labels.push([x,y+dy,w]);c.fillStyle='#c2d8ed';c.fillText(name,x,y+dy,w-5);break
   }
  }
 }
 c.font='bold 17px system-ui';
 let count=0;
 for(const [id,a] of Object.entries(tracks)){
  if(who.value&&who.value!==id)continue;
  const i=lastAt(a,t);if(i<0)continue;
  const [at,x,y,dead]=a[i], b=a[i+1];
  if(t-at>(coarse?120:2))continue;
  const blend=!coarse&&b&&b[0]-at<2&&b[0]>at?(t-at)/(b[0]-at):0;
  const [u,v]=points(x+(blend?(b[1]-x)*blend:0),y+(blend?(b[2]-y)*blend:0));
  const color=colors[Number(id.slice(-2))%colors.length];
  c.strokeStyle=color;c.lineWidth=3;c.globalAlpha=.55;c.beginPath();
  for(let j=Math.max(0,i-10);j<=i;j++){
   if(at-a[j][0]>7||coarse)continue;
   c.lineTo(...points(a[j][1],a[j][2]))
  }
  c.lineTo(u,v);c.stroke();c.globalAlpha=dead ? 0.6 : 1;
  c.fillStyle=color;c.beginPath();c.arc(u,v,15,0,2*Math.PI);c.fill();
  c.fillStyle='#06192a';c.fillText(id.slice(-2),u,v+6);c.globalAlpha=1;count++
 }
 c.fillStyle='#77ead4';c.fillText(count?ship.toUpperCase()+'   /   '+count+' signals':'MEETING OR GAP IN TRACKING',530,536);
 const list=who.value?highlights.filter(r=>r[1]===who.value):highlights;
 const event=list[lastAt(list,t)];
 el('caption').textContent=event&&t-event[0]<12?event[1]+'   /   '+event[2]+'   '+event[3]:'Select a guest or skip to a highlight.';
}
el('quality').textContent=coarse?'Room estimates only • older recording':'Sampled positions • faded markers are ghosts • schematic map';
el('back').onclick=()=>{seek.value=Number(seek.value)-10;draw()};
el('next').onclick=()=>{const n=highlights.find(r=>r[0]>base+Number(seek.value)+.08&&(!who.value||who.value===r[1]));
 seek.value=n?n[0]-base:0;draw()};
"""

def render(view, rows, tracks, deck=None):
    ship, skeld, discovered = deck or ('The Skeld', True, {})
    rooms={i:[PLACES[i],list(WAYPOINTS[i])] for i in range(1,15)}
    if not skeld:
        rooms = discovered
    coarse=not tracks
    if coarse and skeld:
        tracks={}
        for at,seat,kind,value in rows:
            if kind=='Room' and value in PLACES[1:15]:
                tracks.setdefault(seat,[]).append([at,*WAYPOINTS[PLACES.index(value)],0])
    def encode(obj):
        return json.dumps(obj,ensure_ascii=True,separators=(',',':')).replace('<',r'\u003c')
    # Populate untrusted data last, after all template substitutions.
    code=SCRIPT.replace('TRACKDATA',encode(tracks)).replace('ROOMDATA',encode(rooms))
    code='const coarse='+encode(coarse)+', skeld='+encode(skeld)+', ship='+encode(ship)+';\n'+code
    return (view.replace('</header>', '</header>'+PANEL)
            .replace('const base=rows[0]',code+'\nconst base=rows[0]')
            .replace('const until=Number(seek.value);','const until=Number(seek.value);scene(base+until);')
            .replace('seek.max=seek.value=rows.at(-1)[0]-base;', 'seek.max=Math.max(rows.at(-1)[0],...Object.values(tracks).map(a=>a.at(-1)[0]))-base;seek.value=0;')
            .replace("seek.value=+seek.value+1","seek.value=+seek.value+Number(el('speed').value)/10")
            .replace('},250)','},100)')
            .replace('const rows=ROWS,','const rows='+encode(rows)+',',1))
