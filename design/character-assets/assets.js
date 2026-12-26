// 仅使用模拟资产。头像取自公开 NPC，物品名与空间站名来自本项目 SDE。
const pilots = [
  { name:'Aria Voss', img:3003981, color:'#339cf3', sp:'82,450,320', wallet:'8,725,604,210', corp:'远星工业', skill:'高级批量生产 V', progress:72 },
  { name:'Kael Arden', img:3004465, color:'#18b69f', sp:'48,913,650', wallet:'2,133,420,000', corp:'星海重工', skill:'矿冶提升理论 IV', progress:45 },
  { name:'Miro Ren', img:3019488, color:'#9377ed', sp:'35,178,462', wallet:'971,435,800', corp:'远星工业', skill:'运输舰操作 V', progress:84 }
];
const places = {
  j:['伏尔戈','吉他','吉他 IV - 卫星 4 - 加达里海军 组装车间','空间站',60003760],
  p:['伏尔戈','皮尔米特','皮尔米特 - 北辰工业园','玩家建筑',1040012012345],
  a:['多美','艾玛','艾玛 VIII - 皇室专署集团 学院','空间站',60008494],
  d:['金纳泽','多迪谢','多迪谢 IX - 卫星 20 - 联邦海军 组装车间','空间站',60011866],
  s:['长征','索巴色基','索巴色基 X - 卫星 1 - 加达里海军 组装车间','空间站',60003925],
  u:['','未解析','位置 ID 1038095246012','无访问权限',1038095246012]
};
const types = {
  34:['三钛合金','Tritanium','矿物'], 35:['类晶体胶矿','Pyerite','矿物'],
  36:['类银超金属','Mexallon','矿物'], 37:['同位聚合体','Isogen','矿物'],
  38:['超新星诺克石','Nocxium','矿物'], 40:['超噬矿','Megacyte','矿物'],
  209:['鞭挞重型导弹','Scourge Heavy Missile','弹药'],
  210:['鞭挞轻型导弹','Scourge Light Missile','弹药'],
  2456:['地精灵 II','Hobgoblin II','无人机'],2185:['战锤 II','Hammerhead II','无人机'],
  649:['狐鼬级','Tayra','舰船'], 12005:['伊什塔级','Ishtar','舰船'],
  17715:['毒蜥级','Gila','舰船'], 12729:['天鹤级','Crane','舰船'],
  3296:['大型标准货柜','Large Standard Container','货柜与集装箱'],
  17366:['空间站集装箱','Station Container','货柜与集装箱'],
  2048:['损伤控制 II','Damage Control II','装备'],
  12076:['50MN微型跃迁推进器 II','50MN Microwarpdrive II','装备'],
  4051:['氮燃料块','Nitrogen Fuel Block','燃料'],
  16274:['氦同位素','Helium Isotopes','燃料'],
  28668:['纳米体修复粘合剂','Nanite Repair Paste','消耗品']
};
// 父物品指向同一角色的记录。由完整明细生成路径，过滤列表不会破坏位置链。
const raw = [
  // 编号、类型、数量、角色、上级编号或地点、仓位、自定义名称
  [1,34,6000000,0,21,''],        [2,35,4580000,1,22,''],
  [3,34,3500000,1,'p','物品机库'], [4,36,2760200,0,'j','物品机库'],
  [5,34,2000000,2,'a','物品机库'], [6,37,920000,2,'d','物品机库'],
  [7,16274,865000,0,'p','物品机库'],[8,34,496000,2,'u','物品机库'],
  [9,35,371200,0,21,''],         [10,34,244000,1,22,''],
  [11,38,213650,1,'s','物品机库'],[12,34,168000,0,'a','物品机库'],
  [13,34,72000,0,26,''],         [14,40,57520,2,'d','物品机库'],
  [15,4051,15000,1,'p','物品机库'],[16,209,8000,1,27,'货柜舱'],
  [17,210,3600,0,24,'货柜舱'],    [18,28668,2000,0,24,'货柜舱'],
  [19,2456,5,0,24,'无人机舱'],   [20,2185,10,0,24,'无人机舱'],
  [21,17366,1,0,'j','物品机库','矿物储备 A'],
  [22,17366,1,1,'s','物品机库','工业原料'],
  [23,649,1,0,'j','舰船机库','晨星号'],
  [24,12005,1,0,'p','舰船机库','逐光号'],
  [25,12729,1,2,'a','舰船机库','夜航号'],
  [26,3296,1,0,23,'货柜舱','矿物 02'],
  [27,17715,1,1,'p','舰船机库','海燕号'],
  [28,2048,1,0,24,'低槽 1'],    [29,12076,1,0,24,'中槽 2'],
  [30,2456,12,2,'d','物品机库'], [31,36,43000,0,23,'货柜舱'],
  [32,209,75000,2,25,'货柜舱'],  [33,2048,3,1,'p','物品机库'],
  [34,2185,8,1,27,'无人机舱'],   [35,28668,500,1,27,'货柜舱']
];

// 24 个角色。额外的示例角色使用首字母头像，避免为大量角色请求肖像。
const moreNames=['Eira Sol','Taro Vale','Sena Ray','Vega Kiro','Kira Day','Nova Kade','Mara Flint',
  'Tess Grey','Mira Hale','Noel Yun','Ken Val','Calder Jin','Sora Lin','Vera Sato','Emil Vey',
  'Evan Wolf','June Kiel','Mina Vega','Zoe Nova','Ren Kay','Lin Sky'];
moreNames.forEach((name,n)=>{
  const owner=pilots.push({...pilots[n%3],name,img:null})-1;
  const id=1000+100*owner;
  const stations=['j','s','d','p','a'];
  raw.push([id,34,1000+750*n,owner,stations[n%5],'物品机库']);
  const supply=[35,36,37,38,40,209,210,2456,2185,2048,4051,16274,28668];
  for(let h=0;h<4;h++){
    const box=id+1+h*14;
    raw.push([box,17366,1,owner,stations[(h+n)%5],'物品机库',`物资箱 ${h+1}`]);
    supply.forEach((type,t)=>{
      const max=[36000,24000,6600,900,600,4800,3600,12,10,5,200,3000,500][t];
      raw.push([box+1+t,type,1+(241*owner+1777*h+113*t)%max,owner,box,'']);
    });
  }
});
const ids=new Map(raw.map(r=>[r[0],r]));
const assets=raw.map(([id,type,qty,owner,parent,slot,alias])=>{
  const trail=slot?[['hold',slot]]:[];
  const seen=new Set([id]);
  while(typeof parent==='number'){
    const record=ids.get(parent);
    if(!record||record[3]!==owner||seen.has(parent))throw Error('无效的模拟资产关系');
    seen.add(parent);
    const [,kind,,,next,bay,name]=record;
    trail.unshift([types[kind][2]==='舰船'?'ship':'box',name,types[kind][0],parent]);
    if(bay)trail.unshift(['hold',bay]);
    parent=next;
  }
  return {id,type,qty,owner,alias,site:parent,trail};
});
const allOwners=pilots.map((_,i)=>i);
const itemId=id=>String(1056723981000+id);

// 与商业估价的卖单分支一致，示例行情仅用于设计稿。价格和数量在汇总后计算。
const priceModes={top:'卖单最低价',five:'卖单前 5% 均价',available:'卖单按量加权价'};
const price={mode:'top',percent:100};
const mockSell={34:4.32,35:12.38,36:53.4,37:169.8,38:879.0,40:2410,209:32.51,210:17.3,
  2456:459900,2185:692000,649:1460000,12005:198800000,17715:271500000,12729:153000000,
  17366:14600,2048:388500,12076:1325000,4051:18920,16274:568.4};
const books=new Map(Object.entries(mockSell).map(([type,first])=>[Number(type),
  Array.from({length:60},(_,i)=>({unit:Math.round(first*(1+i*.01)*100)/100,volume:Math.max(1,Math.floor(12000000/first))}))]));
// 3296 演示无卖单时使用历史均价，28668 演示历史和卖单都缺失。
const history={3296:[33650,34001,33400,34241,33608,33560,35960]};
function quote(type,amount){
  const orders=books.get(type)||[];
  let unit=0,source=priceModes[price.mode];
  if(orders.length){
    if(price.mode==='five'){
      const n=Math.max(1,Math.floor(orders.length*.05));
      unit=orders.slice(0,n).reduce((v,o)=>v+o.unit,0)/n;
    } else if(price.mode==='available'){
      let cost=0,filled=0;
      for(const o of orders){
        const take=Math.min(o.volume,amount-filled);
        cost+=o.unit*take;
        filled+=take;
        if(filled===amount)break;
      }
      if(filled)unit=cost/filled;
    } else unit=orders[0].unit;
  }
  if(unit<=0){
    const days=history[type]||[];
    if(days.length){
      const remove=days.length>1;
      unit=Math.ceil((days.reduce((a,b)=>a+b,0)-(remove?Math.max(...days):0))/(days.length-Number(remove)));
      source='历史均价';
    } else source='无报价';
  }
  return {unit:unit*price.percent/100,source};
}
function analyse(rows){
  const groups=new Map();
  for(const r of rows){
    if(!groups.has(r.type))groups.set(r.type,{type:r.type,qty:0,items:[],owners:new Set(),sites:new Set()});
    const g=groups.get(r.type);
    g.items.push(r);g.qty+=r.qty;g.owners.add(r.owner);g.sites.add(r.site);
  }
  let amount=0,value=0;
  const missing=[],fallback=[];
  for(const g of groups.values()){
    Object.assign(g,quote(g.type,g.qty));
    g.value=g.qty*g.unit;
    amount+=g.qty;value+=g.value;
    if(g.source==='无报价')missing.push(types[g.type][0]);
    if(g.source==='历史均价')fallback.push(types[g.type][0]);
  }
  return {rows,groups,amount,value,missing,fallback};
}

const $ = s=>document.querySelector(s);
const root=document.documentElement;
const paths={
  menu:'M3 6h18M3 12h18M3 18h18', down:'m6 9 6 6 6-6', right:'m9 5 7 7-7 7',
  x:'M6 6l12 12M6 18 18 6', search:'M18 10.5a7.5 7.5 0 1 1-15 0 7.5 7.5 0 0 1 15 0Zm-2 5.5 5 5',
  refresh:'M20 4v6h-6M4 20v-6h6M20 10A8 8 0 0 0 5 8m-1 6a8 8 0 0 0 15 2',
  sun:'M17 12a5 5 0 1 1-10 0 5 5 0 0 1 10 0Zm-5-10v2m0 16v2M2 12h2m16 0h2M5 5l1.5 1.5M17.5 17.5 19 19M5 19l1.5-1.5M17.5 6.5 19 5',
  moon:'M21 14.6A9 9 0 0 1 9.4 3 9 9 0 1 0 21 14.6Z',
  pin:'M19 10c0 5-7 12-7 12S5 15 5 10a7 7 0 0 1 14 0Zm-4.5 0a2.5 2.5 0 1 1-5 0 2.5 2.5 0 0 1 5 0Z',
  people:'M12 8a4 4 0 1 1-8 0 4 4 0 0 1 8 0ZM1.5 20v-1a6.5 5 0 0 1 13 0v1M16 4a4 4 0 0 1 0 8m1 2q5 1 5 6',
  box:'M3 7l9-5 9 5v10l-9 5-9-5ZM3 7l9 5 9-5m-9 5v10M8 4.5l9 5',
  ship:'M12 2 2 20l10-5 10 5ZM12 2v13', hold:'m3 9 9-6 9 6v12H3ZM7 21V11h10v10M7 14h10M7 17h10',
  copy:'M9 8h10q2 0 2 2v9q0 2-2 2H9q-2 0-2-2v-9q0-2 2-2ZM3 16V5q0-2 2-2h10',
  warn:'M10.3 4a2 2 0 0 1 3.4 0L22 19q.7 2-2 2H4q-2.7 0-2-2ZM12 9v5m0 3v.1',
  group:'M3 3h7v7H3Zm11 0h7v7h-7ZM3 14h7v7H3Zm11 0h7v7h-7Z',
  list:'M4 5h1m4 0h11M4 12h1m4 0h11M4 19h1m4 0h11',
  sum:'M4 18h16M4 12h11M4 6h5', reset:'M3 4h18l-7 8v3m-4 5v-8L3 4m13 12 6 6m0-6-6 6',
  order:'M12 3v17m-6-6 6 6 6-6', check:'m5 12 4 4 10-10',
  clock:'M21 12a9 9 0 1 0-18 0 9 9 0 1 0 18 0ZM12 7v5l3 2',
  close:'M5 5l14 14M5 19 19 5', mini:'M3 12h18', max:'M4 4h16v16H4z',
  chart:'M3 3v18h18M7 16l4-5 4 2 6-8',
  stack:'m2 8 10-5 10 5-10 5ZM2 12l10 5 10-5M2 16l10 5 10-5'
};
function icon(name,n=16) {
  return `<svg class="i ${name}" width="${n}" height="${n}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="${paths[name]}"/></svg>`;
}
function picture(type,n=34) {
  const [label,,group]=types[type];
  const variant=['无人机','舰船'].includes(group)?'render':'icon';
  return `<span class="pic" style="--size:${n}px">${icon('box',n*.64)}<img src="https://images.evetech.net/types/${type}/${variant}?size=64" alt="${label}"></span>`;
}
function avatar(i,n=22) {
  const p=pilots[i];
  if(!p.img)return `<span class="avatar" style="--size:${n}px;--color:${p.color}">${p.name[0]}</span>`;
  return `<span class="avatar" style="--size:${n}px;--color:${p.color}">${p.name[0]}<img src="https://images.evetech.net/characters/${p.img}/portrait?size=128" alt=""></span>`;
}
document.addEventListener('error',e=>{if(e.target.tagName==='IMG')e.target.hidden=true},true);
const num=n=>n.toLocaleString('en-US');
const money=n=>n.toLocaleString('en-US',{minimumFractionDigits:2,maximumFractionDigits:2});
const params=new URLSearchParams(location.search);
let single=params.get('view')==='character',pilot=0,openMenu='',result,ordered=[],dialogState;
const paging=(size=20)=>({page:1,size});
const defaults=()=>({people:allOwners,place:'',group:'',query:'',grouped:false,by:'qty',asc:false,...paging()});
const states=[defaults(),...pilots.map((p,i)=>({...defaults(),people:[i],size:10}))];
let state=states[single?pilot+1:0];
state.query=params.get('q')||'';
state.grouped=params.get('view')==='summary';
root.classList.toggle('dark',params.get('theme')==='dark');
$('#lens').innerHTML=icon('search',17);
$('#clear').innerHTML=icon('x',16);
$('#fold').innerHTML=icon('menu',17);
$('#window').innerHTML=['mini','max','close'].map(i=>icon(i,14)).join('');
$('#reset').innerHTML=icon('reset',17);
const notice=s=>{
  clearTimeout(notice.timer);
  $('#notice').textContent=s;
  $('#notice').hidden=false;
  notice.timer=setTimeout(()=>$('#notice').hidden=true,2400);
};

const navigation=[
  ['home','主页'],['characters','角色'],['business','商业',1],['industry','工业',1],
  ['industryPlan','制造计划'],['industryPlanetary','行星开发'],['industryBlueprints','蓝图浏览器'],
  ['industryInventory','库存'],['assets','资产'],['gamePreview','多开'],['channel','频道',1],
  ['translation','翻译',1],['guides','攻略',1],['wormhole','虫洞'],['links','快速链接'],
  ['map','星图'],['zkb','Zkillboard'],['database','数据库'],['eveSettingsSync','配置同步'],['tools','小工具',1],
  ['assistant','AI 助手'],['settings','设置']
];
function drawNav() {
  const render=([id,label,tree])=>{
    const child=id.startsWith('industry')&&id!=='industry'||id==='assets';
    if(child && single)return '';
    const current=id===(single?'characters':'assets');
    const glyph=id==='assets'?`<span class="navAsset">${icon('stack',19)}</span>`:`<img src="../branding/icons/nav_${id}.svg" alt="">`;
    return `<button title="${label}" class="navrow ${child?'sub':''} ${current?'current':''}" ${['assets','characters','industry'].includes(id)?`data-nav="${id}"`:'disabled'}>${glyph}<span class="navlabel">${label}</span>${tree?icon(id==='industry'&&!single?'down':'right',13):''}</button>`;
  };
  $('nav').innerHTML=`<div class="links">${navigation.slice(0,-2).map(render).join('')}</div><div>${navigation.slice(-2).map(render).join('')}</div>`;
}
function profile(){
  const p=pilots[pilot];
  const stats=[['出生','2018-03-14'],['SP',p.sp+'  (125,000)'],['LP','326,500'],['安全等级','4.82'],['个人钱包',p.wallet+' ISK'],['势力',p.corp+'  [NOVA]']];
  return `<div class="panel identity">
    ${avatar(pilot,100)}<h2>${p.name}</h2>
    ${stats.map(([key,value])=>`<div class="stat"><span>${key}</span>${value}</div>`).join('')}
  </div>
  <div class="panel">
    <div class="split">技能队列 <b>${p.progress}%</b></div>
    <div class="progress"><i style="width:${p.progress}%"></i></div>
    <div class="split"><strong>${p.skill}</strong><span>2 天 13 小时</span></div>
  </div>
  <div class="panel">
    <div class="split">ZKillboard <span>近 30 天</span></div>
    <div class="zkb">${['击毁','击毁 ISK','损失','损失 ISK'].map((s,i)=>`<div>${s}<b>${[28,'2.8 B',3,'125 M'][i]}</b></div>`).join('')}</div>
    <div class="fake">ZKB</div>
  </div>`;
}
function switchView(isSingle,i=pilot) {
  single=isSingle;pilot=i;
  state=states[single?pilot+1:0];
  root.classList.toggle('single',single);
  $('#theme').innerHTML=icon(root.classList.contains('dark')?'sun':'moon',16);
  drawNav();
  $('#profile').innerHTML=single?profile():'';
  $('#tabs').innerHTML=single?`<span>全部角色</span>${[...new Set([0,1,2,pilot])].map(i=>`<button class="tab ${pilot===i?'active':''}" data-pilot="${i}">${avatar(i,19)}${pilots[i].name}</button>`).join('')}`:'';
  $('#pagehead').innerHTML=single?
    `<div class="tabstrip">${['总览','技能','克隆','钱包','邮件','合同','工业','资产'].map((t,i)=>`<span class="tab ${i===7?'active':''}">${t}</span>`).join('')}</div>
      <button class="flat" data-refresh title="刷新角色资产">${icon('refresh',17)}</button>`:
    `<h1>资产</h1><span class="server">欧服 · Tranquility</span>
      <div class="spacer"></div><span id="status"></span><button class="field" data-refresh>${icon('refresh')}刷新</button>`;
  $('#query').placeholder=single?'搜索物品或类型 ID':'搜索物品中英文名、自定义名称或类型 ID';
  $('#query').value=state.query;
  update(false);
}

function formatTrail(r,full=false) {
  return r.trail.map(([kind,label,category])=>{
    if(!full && r.trail.length>1 && ['舰船机库','物品机库'].includes(label))return '';
    const title=full&&category?`${category}「${label}」`:label;
    return `<span class="step">${kind!=='hold'||full?icon(kind,14):''}${title}</span>`;
  }).filter(Boolean).join(icon('right',11));
}
function fullAddress(r) {
  const [region,system,name]=places[r.site];
  return [region,system,name,...r.trail.map(([,l,t])=>t?`${t}「${l}」`:l)].filter(Boolean).join('  ›  ');
}
function visible(){
  const q=state.query.trim().toLowerCase();
  const owners=new Set(state.people);
  return assets.filter(r=>{
    const [cn,en,cat]=types[r.type];
    if(!owners.has(r.owner)||state.place&&r.site!==state.place||state.group&&cat!==state.group)return false;
    return /^\d+$/.test(q)?String(r.type)===q:[cn,en,r.alias||''].some(v=>v.toLowerCase().includes(q));
  });
}
function order(a,b){
  function key(r){
    switch(state.by){
      case 'owner':return pilots[r.owner].name;
      case 'system':return places[r.site][1];
      case 'site':return places[r.site][2];
      case 'type':return types[r.type][0];
      case 'records':return r.items.length;
      case 'owners':return r.owners.size;
      case 'sites':return r.sites.size;
      case 'value':return r.value??r.qty*result.groups.get(r.type).unit;
      default:return r[state.by];
    }
  }
  const x=key(a),y=key(b);
  return (state.asc?1:-1)*(typeof x==='number'?x-y:x.localeCompare(y,'zh-CN'))||((a.id??a.type)-(b.id??b.type));
}
function pageSlice(rs,p){
  const pages=Math.max(1,Math.ceil(rs.length/p.size));
  p.page=Math.max(1,Math.min(pages,p.page));
  const start=(p.page-1)*p.size;
  return {start,pages,items:rs.slice(start,start+p.size)};
}
function pager(p,slice,count,scope='main'){
  const {start,pages,items}=slice;
  const links=pages<=5?Array.from({length:pages},(_,i)=>i+1):
    [...new Set([1,Math.max(2,Math.min(p.page-1,pages-3)),Math.max(3,Math.min(p.page,pages-2)),Math.min(pages-1,Math.max(4,p.page+1)),pages])];
  const item=(page,label,disabled,title)=>`<button data-page="${page}" title="${title}" ${disabled?'disabled':''} ${title===String(p.page)?'aria-current="page"':''}>${label}</button>`;
  return `<div class="pageInner" data-scope="${scope}">
    <span class="range">${items.length?`${num(start+1)}–${num(start+items.length)} / `:''}共 ${num(count)} ${scope==='main'&&state.grouped?'种':'条'}</span>
    <select data-size aria-label="每页条数">${[10,20,50,100].map(n=>`<option ${n===p.size?'selected':''} value="${n}">${n} 条/页</option>`).join('')}</select>
    <div class="pagenos">
    ${item(p.page-1,icon('right',13),p.page<=1,'上一页')}
    ${links.map((n,i)=>(i&&links[i-1]<n-1?'<span>…</span>':'')+item(n,n,false,String(n))).join('')}
    ${item(p.page+1,icon('right',13),p.page>=pages,'下一页')}
    </div>
    ${pages>1?`<label class="jump">跳至<input type="text" inputmode="numeric" aria-label="跳至页码，回车确认" data-jump value="${p.page}"> / ${pages} 页</label>`:''}
  </div>`;
}
function priceNote(g){
  return g.source==='无报价'?'无报价':money(g.value);
}
function drawTotal(){
  const {amount,groups,value,missing,fallback}=result;
  $('#total').innerHTML=`<div class="metric">${icon('stack',19)}<div>总数量<b id="amount">${num(amount)}</b></div></div>
    <div class="metric">${icon('group',18)}<div>物品类型数<b id="typeCount">${num(groups.size)}</b></div></div>
    <div class="metric money">${icon('chart',18)}<div>总估值 <span>ISK</span><b id="worth">${money(value)}</b></div></div>
    <button id="pricing" data-menu="pricing" title="商业估价 · 选择卖单计价方式">伏尔戈 · ${priceModes[price.mode]} × ${price.percent}% ${icon('down',13)}</button>`;
  const unknown=result.rows.filter(r=>r.site==='u').length;
  $('#counts').innerHTML=`${unknown?`<button class="warn" data-unknown title="筛选未解析位置">${icon('warn',14)}${unknown} 条位置未解析</button>`:''}
    ${missing.length||fallback.length?`<button data-menu="quotes" id="quotes" title="查看估价说明">${[fallback.length&&`${fallback.length} 种用历史均价`,missing.length&&`${missing.length} 种无报价`].filter(Boolean).join(' · ')}${icon('down',12)}</button>`:''}
    ${single?`<span class="sync">${icon('clock',13)}14:32</span>`:''}`;
}

function drawHeader(){
  const cols=state.grouped?
    [['type','物品'],['qty','合计数量'],['unit','卖单价 (ISK)'],['value','估值 (ISK)'],['records','记录数'],...(!single?[['owners','持有角色']]:[]),['sites','站点数']]:
    [['type','物品'],['qty','数量'],['value','估值 (ISK)'],...(!single?[['owner','所属角色']]:[]),['system','星系 / 星域'],['site','存放位置']];
  $('#columns').innerHTML=cols.map(([k,label])=>`<button class="cell ${k}" data-sort="${k}">${label}${state.by===k?icon('order',13):''}${k==='qty'?'<small class="compactPrice">估值 (ISK)</small>':''}</button>`).join('')+'<span></span>';
  $('#columns').classList.toggle('asc',state.asc);
}
function siteCells(r){
  const [region,system,name,kind]=places[r.site];
  return `<div class="cell system">${r.site==='u'?`<span class="warn">${icon('warn',14)}未解析</span><small>${kind}</small>`:`${system}<small>${region}</small>`}</div>
    <div class="cell site" title="${fullAddress(r)}"><div class="ellipsis"><span class="compact">${region?region+' › ':'未解析 › '}${region&&!name.startsWith(system)?system+' › ':''}</span>${name}</div><small>${formatTrail(r)}</small></div>`;
}
function ownerCell(r){
  if(single)return '';
  return `<span class="cell owner">${avatar(r.owner,23)}${pilots[r.owner].name}</span>`;
}
function ownersCell(g){
  const list=[...g.owners];
  return `<span class="cell owners" title="${list.map(i=>pilots[i].name).join('、')}">${list.slice(0,3).map(i=>avatar(i,23)).join('')}${list.length>3?`<em>+${list.length-3}</em>`:''}</span>`;
}
function drawRow(r){
  const group=state.grouped,g=result.groups.get(r.type);
  const [cn,en]=types[r.type];
  const worth=g.source==='无报价'?'无报价':money(r.qty*g.unit);
  const item=`<div class="cell type" title="${cn} · ${en} · ${r.type}">${picture(r.type)}<div class="ellipsis"><b>${cn}</b><small>${r.alias||en}</small></div></div>
    <div class="cell qty"><b>${num(r.qty)}</b><small class="compactPrice">${worth}</small></div>`;
  const value=`<span class="cell value" title="${g.source}">${worth}</span>`;
  const cells=group?`<span class="cell unit">${r.source==='无报价'?'—':money(r.unit)}${r.source==='历史均价'?'<small>历史均价</small>':''}</span>${value}
    <span class="cell records">${num(g.items.length)}</span>${single?'':ownersCell(g)}<span class="cell sites">${g.sites.size}</span>`:
    value+ownerCell(r)+siteCells(r);
  return `<div class="grid row" data-row="${group?r.type:r.id}" tabindex="0" role="button" aria-haspopup="dialog">
    ${item}${cells}<span class="expand" title="${group?'查看全部记录':'查看存放位置'}">${icon('right',15)}</span></div>`;
}
function renderPage(){
  const slice=pageSlice(ordered,state);
  $('#rows').innerHTML=ordered.length?slice.items.map(drawRow).join(''):
    `<div class="empty">${icon('search',30)}<h3>没有符合条件的资产</h3><button class="link" data-reset>清空搜索和筛选</button></div>`;
  $('#pages').innerHTML=pager(state,slice,ordered.length);
  $('#rows').scrollTop=0;
}
function update(resetPage=true){
  if(resetPage)state.page=1;
  const ps=state.people;
  if(!single)$('#status').innerHTML=`<i></i>${ps.length} 个角色已同步 <span>·</span> 14:32`;
  const labels={
    people:[ps.length===pilots.length?`全部角色 (${pilots.length})`:ps.length===1?pilots[ps[0]].name:`已选 ${ps.length} 个角色`,ps.length!==pilots.length],
    place:[state.place?places[state.place][1]:'全部位置',state.place],
    group:[state.group||'全部类别',state.group]
  };
  for(const [id,[label,filtered]] of Object.entries(labels)){
    const el=$('#'+id);
    el.innerHTML=icon(id==='place'?'pin':id)+`<span>${label}</span>`+icon('down',13);
    el.classList.toggle('filtered',Boolean(filtered));
  }
  $('#searchbox').classList.toggle('filled',!!state.query);
  $('#query').value=state.query;
  root.classList.toggle('grouped',state.grouped);
  $('#views').innerHTML=['资产明细','按物品汇总'].map((t,i)=>`<button class="${i===Number(state.grouped)?'active':''}" data-mode="${i}">${icon(i?'sum':'list',16)}${t}</button>`).join('');
  result=analyse(visible());
  ordered=(state.grouped?[...result.groups.values()]:result.rows.slice()).sort(order);
  drawTotal();drawHeader();renderPage();
}

const closeButton=`<button class="flat" data-dismiss title="关闭" aria-label="关闭">${icon('x',19)}</button>`;
function openRecords(type){
  const all=assets.filter(r=>r.type===type&&state.people.includes(r.owner));
  const current=result.groups.get(type);
  dialogState={...paging(10),type,all:analyse(all).groups.get(type),current,showAll:true};
  renderRecords();
  $('#records').showModal();
}
function renderRecords(){
  const d=dialogState,g=d.showAll?d.all:d.current;
  const [cn,en]=types[g.type];
  const rows=g.items.slice().sort((a,b)=>b.qty-a.qty||a.id-b.id);
  const slice=pageSlice(rows,d);
  const scoped=d.current.items.length!==d.all.items.length;
  const scope=single?'当前角色':`已选 ${state.people.length} 个角色`;
  const buckets=new Map();
  for(const r of rows)buckets.set(r.owner,(buckets.get(r.owner)||0)+r.qty);
  const parts=[...buckets].sort((a,b)=>b[1]-a[1]);
  const lead=parts.slice(0,3).map(([i,n])=>[pilots[i].name,n,pilots[i].color]);
  if(parts.length>3)lead.push([`其他 ${parts.length-3} 人`,parts.slice(3).reduce((n,p)=>n+p[1],0),'#94a5bb']);
  const bar=single?'':`<div class="shares">
    <div class="bar">${lead.map(([,n,c])=>`<i style="flex:${n};background:${c}"></i>`).join('')}</div>
    <div class="legend">${lead.map(([name,n,c])=>`<span><i style="background:${c}"></i>${name} <b>${num(n)}</b></span>`).join('')}</div></div>`;
  $('#records').innerHTML=`<div class="modalTitle"><h2 id="typeTitle">同类资产明细</h2><span>${scope} · ${d.showAll?'全部位置':'当前筛选'}</span><div class="spacer"></div>${closeButton}</div>
    <div class="modalSummary">
      <div class="ident">${picture(g.type,44)}<div><b>${cn}</b><small>${en} · ${g.type}</small></div></div>
      <div>合计数量<b>${num(g.qty)}</b></div><div>卖单价 (ISK)<b>${g.source==='无报价'?'—':money(g.unit)}</b></div>
      <div>合计估值 (ISK)<b class="blue">${priceNote(g)}</b></div>
    </div>${bar}
    <div class="recordLabel"><strong>逐条记录</strong><span>${single?'':`${g.owners.size} 个角色 · `}${g.sites.size} 个站点</span>
      <div class="spacer"></div>${scoped?`<button class="link" data-scope-toggle>${d.showAll?`仅当前筛选（${d.current.items.length} 条）`:`查看全部（${d.all.items.length} 条）`}</button>`:''}
    </div>
    <div class="recordGrid recordHeader"><span>序号</span><span class="rightText">数量</span><span class="rightText">估值 (ISK)</span>${single?'':'<span>所属角色</span>'}<span>星系 / 星域</span><span>存放位置</span><span></span></div>
    <div class="recordList">${slice.items.map((r,i)=>`<button class="recordGrid" data-location="${r.id}" title="查看存放位置">
      <span>${slice.start+i+1}</span><b class="rightText">${num(r.qty)}</b><span class="rightText">${g.source==='无报价'?'—':money(r.qty*g.unit)}</span>
      ${ownerCell(r)}${siteCells(r)}${icon('right',14)}</button>`).join('')}</div>
    <div class="pager">${pager(d,slice,rows.length,'records')}</div>`;
}
function openLocation(id){
  const r=assets.find(a=>a.id===id);
  const g=$('#records').open?(dialogState.showAll?dialogState.all:dialogState.current):result.groups.get(r.type);
  const [region,system,station,kind,siteId]=places[r.site];
  const [cn,en]=types[r.type];
  const chain=region?[['group','星域',region],['pin','星系',system],['hold',kind,station,siteId]]:
    [['warn','位置未解析',station,'无访问权限']];
  for(const [key,label,category,parent] of r.trail){
    const kind=key==='ship'?'舰船':key==='box'?'集装箱':label.includes('机库')?'机库':label.includes('槽')?'装备槽':'舱位';
    chain.push([key,kind,category?`${category}「${label}」`:label,parent?itemId(parent):'']);
  }
  $('#location').innerHTML=`<div class="modalTitle"><h2 id="locationTitle">存放位置</h2><div class="spacer"></div>${closeButton}</div>
    <div class="modalSummary">
      <div class="ident">${picture(r.type,44)}<div><b>${cn}</b><small>${r.alias||en} · ${r.type}</small></div></div>
      <div>本条数量<b>${num(r.qty)}</b></div>
      <div>本条估值 (ISK)<b class="blue">${g.source==='无报价'?'无报价':money(r.qty*g.unit)}</b></div>
    </div>
    <div class="holder">${single?'':`所属角色 ${avatar(r.owner,23)}<button class="link" data-pilot="${r.owner}" title="查看该角色资产">${pilots[r.owner].name} ${icon('right',12)}</button>`}<div class="spacer"></div>物品 ID ${itemId(id)}</div>
    <div class="steps">${chain.map(([glyph,kind,label,key],i)=>`<div class="stop ${i===chain.length-1?'last':''}">
      <span class="marker">${icon(glyph,16)}</span><span>${kind}</span><b>${label}</b><small>${key?(!region&&i===0?key:'ID '+key):''}</small>
    </div>`).join('')}</div>
    <div class="modalFoot"><button data-copy="${id}" class="field">${icon('copy',15)}复制完整路径</button><div class="spacer"></div><button class="primary" data-dismiss>关闭</button></div>`;
  $('#location').showModal();
}

let picker;
function drawPeople(){
  const found=allOwners.filter(i=>pilots[i].name.toLowerCase().includes(picker.q.trim().toLowerCase()));
  const {chosen}=picker;
  const part=pageSlice(found,picker);
  const pages=part.pages;
  $('#peopleList').innerHTML=part.items.map(i=>`<button class="opt ${chosen.has(i)?'checked':''}" data-choice="${i}" aria-pressed="${chosen.has(i)}"><span>${icon('check',14)}</span>${avatar(i)}${pilots[i].name}<small>已同步</small></button>`).join('')||'<p>没有匹配的角色</p>';
  $('#peopleFoot').innerHTML=`<span>已选 ${chosen.size} / ${pilots.length}</span><div class="miniPages"><button data-turn="-1" ${picker.page===1?'disabled':''} title="上一页">${icon('right',13)}</button>${picker.page} / ${pages}<button data-turn="1" ${picker.page===pages?'disabled':''} title="下一页">${icon('right',13)}</button></div>
    <button class="primary" data-apply ${chosen.size?'':'disabled'}>应用</button>`;
}
function menu(key){
  const pop=$('#popup');
  if(openMenu===key||!key){openMenu='';pop.hidden=true;return}
  openMenu=key;
  const anchor=$('#'+key);
  pop.className=key+'Menu';
  const option=(val,label,on,extra='')=>`<button class="opt ${on?'checked':''}" data-choice="${val}"><span>${icon('check',14)}</span>${label}<small>${extra}</small></button>`;
  if(key==='people'){
    picker={...paging(innerHeight<730?5:8),chosen:new Set(state.people),q:''};
    pop.innerHTML=`<div class="popTitle">选择角色<div class="spacer"></div><button class="link" data-all>全选</button><button class="link" data-none>清空</button></div>
      <input id="peopleSearch" placeholder="搜索角色" aria-label="搜索角色"><div id="peopleList"></div><div id="peopleFoot"></div>`;
    drawPeople();
  }else if(key==='place'){
    pop.innerHTML=option('','全部位置',!state.place)+Object.entries(places).map(([id,[region,name]])=>option(id,name,id===state.place,region||'无访问权限')).join('');
  }else if(key==='group'){
    pop.innerHTML=option('','全部类别',!state.group)+[...new Set(assets.map(r=>types[r.type][2]))].map(g=>option(g,g,state.group===g)).join('');
  }else if(key==='pricing'){
    pop.innerHTML=`<div class="popTitle">商业估价 · 伏尔戈</div>${Object.entries(priceModes).map(([k,v])=>option(k,v,k===price.mode)).join('')}
      <label class="factor">卖出百分比 <input type="number" id="percent" value="${price.percent}" min="0" max="10000" step="any">%</label>
      <div class="popTitle">无卖单时使用历史均价</div><button class="primary" data-price>应用</button>`;
  }else if(key==='quotes'){
    pop.innerHTML=`<div class="popTitle">估价说明 · 全部筛选结果</div>
      ${result.fallback.length?`<p>无卖单，按历史均价计算</p><small>${result.fallback.join('、')}</small>`:''}
      ${result.missing.length?`<p>无卖单或历史报价，估值按 0 计算</p><small>${result.missing.join('、')}</small>`:''}`;
  }
  pop.hidden=false;
  const rect=anchor.getBoundingClientRect();
  pop.style.left=Math.min(innerWidth-pop.offsetWidth-12,rect.left)+'px';
  pop.style.top=Math.max(6,Math.min(innerHeight-pop.offsetHeight-8,rect.bottom+5))+'px';
  if(key==='people')$('#peopleSearch').focus();
}

function turn(el,patch){
  const dialog=el.closest('[data-scope]').dataset.scope==='records';
  Object.assign(dialog?dialogState:state,patch);
  if(dialog)renderRecords();else renderPage();
}
document.addEventListener('change',e=>{
  if(e.target.matches('[data-size]'))turn(e.target,{page:1,size:Number(e.target.value)});
});
document.addEventListener('input',e=>{
  if(e.target.id==='query'){state.query=e.target.value;update()}
  if(e.target.id==='peopleSearch'){picker.q=e.target.value;picker.page=1;drawPeople()}
});
function handlePopup(b,d){
  if(openMenu==='people'){
    if('choice' in d){
      const id=Number(d.choice);
      if(picker.chosen.has(id))picker.chosen.delete(id);else picker.chosen.add(id);
    }
    if('all' in d)picker.chosen=new Set(allOwners);
    if('none' in d)picker.chosen.clear();
    if(d.turn)picker.page+=Number(d.turn);
    if('apply' in d){state.people=[...picker.chosen];menu('');update();return}
    if(b)drawPeople();
  }else if(openMenu==='pricing'){
    if(d.choice){
      $('#popup .checked').classList.remove('checked');
      b.classList.add('checked');
    }
    if('price' in d){
      if(!$('#percent').reportValidity())return;
      price.percent=$('#percent').value===''?100:Number($('#percent').value);
      price.mode=$('#popup .checked').dataset.choice;
      menu('');update();
    }
  }else if('choice' in d){state[openMenu]=d.choice;menu('');update()}
}
document.addEventListener('click',async e=>{
  const b=e.target.closest('button'),d=b?.dataset||{},row=e.target.closest('[data-row]');
  if(e.target.closest('#popup')){handlePopup(b,d);return}
  if(d.menu){menu(d.menu);return}
  menu('');
  if('dismiss' in d){b.closest('dialog').close();return}
  if(e.target.matches('dialog')){
    const rect=e.target.getBoundingClientRect();
    if(e.clientX<rect.left||e.clientX>rect.right||e.clientY<rect.top||e.clientY>rect.bottom)e.target.close();
    return;
  }
  if('scopeToggle' in d){
    dialogState.showAll=!dialogState.showAll;dialogState.page=1;renderRecords();return;
  }
  if(d.page)return turn(b,{page:Number(d.page)});
  if(d.location)return openLocation(Number(d.location));
  if(d.copy){
    const address=fullAddress(assets.find(r=>r.id===Number(d.copy)));
    try{
      await navigator.clipboard.writeText(address);b.textContent='路径已复制';
      setTimeout(()=>b.innerHTML=icon('copy',15)+'复制完整路径',1500);
    }catch{window.prompt('复制完整路径',address)}
    return;
  }
  if(d.nav)return switchView(d.nav==='characters');
  if('pilot' in d){
    $('#location').close();$('#records').close();
    return switchView(true,Number(d.pilot));
  }
  if(b?.id==='theme'){root.classList.toggle('dark');b.innerHTML=icon(root.classList.contains('dark')?'sun':'moon',16);return}
  if(b?.id==='fold'){root.classList.toggle('folded');return}
  if('refresh' in d)return notice('示例快照 · 最近同步 14:32，预计下次可更新 15:32');
  if(b?.id==='clear'){state.query='';update();$('#query').focus();return}
  if(b?.id==='reset'||'reset' in d){
    Object.assign(state,defaults(),{size:state.size,people:single?[pilot]:allOwners,grouped:state.grouped});update();return;
  }
  if('unknown' in d){state.place=state.place==='u'?'':'u';update();return}
  if('mode' in d){state.grouped=!!+d.mode;state.by='qty';state.asc=false;update();return}
  if(d.sort){
    state.asc=state.by===d.sort?!state.asc:['type','owner','site','system'].includes(d.sort);
    state.by=d.sort;update();return;
  }
  if(row){
    $('#rows .selected')?.classList.remove('selected');
    row.classList.add('selected');
    row.focus({preventScroll:true});
    if(state.grouped)openRecords(+row.dataset.row);else openLocation(+row.dataset.row);
  }
});
document.addEventListener('keydown',e=>{
  if(e.key==='Enter'&&e.target.matches('[data-jump]')){
    const n=Number(e.target.value);
    turn(e.target,Number.isSafeInteger(n)?{page:n}:{});return;
  }
  if($('dialog[open]'))return;
  if(e.key==='Escape'){
    if(openMenu)menu('');
    else if(state.query){state.query='';update()}
  }
  if(e.ctrlKey&&e.key.toLowerCase()==='f'){e.preventDefault();menu('');$('#query').select()}
  if((e.key==='Enter'||e.key===' ')&&e.target.matches('[data-row]')){e.preventDefault();e.target.click()}
});
// 窗口关闭后释放当前页 DOM 和临时分组，不改变下层窗口的翻页与滚动状态。
for(const dialog of document.querySelectorAll('dialog')){
  dialog.addEventListener('close',()=>{
    if(dialog.open)return;
    dialog.replaceChildren();
    if(dialog.id==='records')dialogState=null;
  });
}
window.addEventListener('resize',()=>menu(''));
switchView(single);
