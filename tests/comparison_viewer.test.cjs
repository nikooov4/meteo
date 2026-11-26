const assert = require('node:assert/strict');
const {readFileSync} = require('node:fs');
const {join} = require('node:path');
const {test} = require('node:test');
const {runInNewContext} = require('node:vm');

const html = readFileSync(join(__dirname,'../web/comparison_viewer.html'),'utf8');
const script = html.match(/<script>([\s\S]*?)<\/script>/)[1];
const mapStyle = readFileSync(join(__dirname,'../web/assets/precipitation_map.js'),'utf8');
const settle = () => new Promise(resolve => setImmediate(resolve));

async function viewer({withArchive = true, selectedArchive = ''} = {}) {
  const elements = new Map();
  const document = {
    addEventListener(name, start) { this.start = start; },
    getElementById(id) {
      if (!elements.has(id))
        elements.set(id, {id,value:'0',events:{},toggleAttribute(){},
          replaceChildren(...options) { this.options=options; this.value=options[0]?.value??''; },
          stepUp() { this.value=String(Number(this.value)+1); },
          on(event, callback) { this.events[event]=callback; }});
      return elements.get(id);
    }
  };
  const rendered = [], relayout = [], requests = [];
  const coordinates = {latitude:[42],longitude:[2]};
  const forecast = {id:'prediction',name:'prediction.nc',start_utc:'2023-03-24T23:00:00Z'};
  const nextForecast = {id:'next-day',name:'next-day.nc',start_utc:'2023-03-25T23:00:00Z'};
  const archives = [
    {id:'auto',name:'Автоматически',coveredHours:withArchive?24:0},
    {id:'amazon',name:'Amazon S3',coveredHours:withArchive?24:0},
    {id:'google',name:'Google ARCO',coveredHours:withArchive?6:0},
    {id:'cds',name:'Copernicus CDS',coveredHours:0}
  ];
  const location = {search:'?forecast=prediction'+(selectedArchive?'&archive='+selectedArchive:'')};
  const history = {replaceState(_,unused,url) { this.url=url; location.search=new URL(url,'http://localhost').search; }};
  runInNewContext(mapStyle+'\n'+script,{document,window:{},URLSearchParams,Float32Array,AbortController,history,
    location,
    Option:class {constructor(label,value){this.label=label;this.value=value;}},
    Plotly:{
      async react(map, traces, layout) { rendered.push({id:map.id,data:traces[0].z,scale:layout.coloraxis,traces,layout}); },
      async relayout(map, changes) { relayout.push({id:map.id,changes}); }
    },
    async fetch(url) {
      const request = new URL(url,'http://localhost');
      requests.push(request);
      const index = Number(request.searchParams.get('index') ?? request.searchParams.get('step'));
      return {ok:true,async json() {
        return ({
          '/land.json':{geometries:[]},'/api/graphcast/files':[forecast,nextForecast],
          '/api/graphcast/metadata':{...(request.searchParams.get('id')==='next-day'?nextForecast:forecast),...coordinates},
          '/api/comparison/archives':{archives,selected:request.searchParams.get('archive') || 'auto'}
        })[request.pathname];
      },async arrayBuffer() {
        return new Float32Array([index+(request.pathname.includes('graphcast')?20:10)]).buffer;
      }};
    }});
  await document.start();
  await settle();
  return {get:id=>document.getElementById(id),rendered,relayout,requests,history};
}

test('switching interval updates both maps on the same grid and precipitation palette',async()=>{
  const view = await viewer();
  assert.deepEqual(view.rendered.slice(-2).map(frame=>[frame.id,frame.data[0][0],frame.scale.cmax]),
    [['archive-map',10,50],['forecast-map',20,50]]);
  const [archive, forecast] = view.rendered.slice(-2);
  assert.deepEqual(archive.traces[0].x,forecast.traces[0].x);
  assert.deepEqual(archive.traces[0].y,forecast.traces[0].y);
  assert.deepEqual(archive.layout,forecast.layout);
  assert.equal(archive.layout.plot_bgcolor,'#edf5fa');
  assert.equal(archive.scale.colorscale[0][1],'#edf5fa');
  assert.equal(archive.scale.colorbar.title.text,'мм за 6 ч');
  assert.equal(archive.traces[1].line.color,'#49556b');
  assert.equal(view.get('interval').textContent,'2023-03-24 23:00 → 2023-03-25 05:00 UTC');
  assert.equal(view.get('archive').value,'auto');
  assert.equal(view.history.url,'/comparison?forecast=prediction');
  assert.equal(view.requests.find(request=>request.pathname==='/api/comparison/frame').searchParams.get('file'),'auto');
  view.get('next').onclick();
  await settle();
  assert.deepEqual(view.rendered.slice(-2).map(frame=>frame.data[0][0]),[11,21]);
  assert.equal(view.get('interval').textContent,'2023-03-25 05:00 → 2023-03-25 11:00 UTC');
  await view.get('archive-map').events.plotly_relayout({'xaxis.range[0]':1,'autosize':true});
  assert.equal(view.relayout[0].id,'forecast-map');
  assert.deepEqual(Object.entries(view.relayout[0].changes),[['xaxis.range[0]',1]]);
});

test('selecting a different forecast resets the archive to auto and uses the new forecast time',async()=>{
  const view = await viewer({selectedArchive:'google'});
  assert.equal(view.get('archive').value,'google');
  assert.equal(view.history.url,'/comparison?forecast=prediction&archive=google');
  assert.equal(view.requests.find(request=>request.pathname==='/api/comparison/frame').searchParams.get('file'),'google');
  view.get('next').onclick();
  await settle();
  view.get('forecast').value='next-day';
  view.get('forecast').onchange();
  await settle();
  assert.equal(view.get('archive').value,'auto');
  assert.equal(view.history.url,'/comparison?forecast=next-day');
  assert.equal(view.get('interval').textContent,'2023-03-25 23:00 → 2023-03-26 05:00 UTC');
  const request = view.requests.filter(request=>request.pathname==='/api/comparison/frame').at(-1);
  assert.deepEqual(Object.fromEntries(request.searchParams),{forecast:'next-day',file:'auto',step:'0'});
});

test('a forecast remains visible when no local archive overlaps',async()=>{
  const view = await viewer({withArchive:false});
  assert.equal(view.get('archive').disabled,false);
  assert.equal(view.get('archive').options.length,4);
  assert.match(view.get('status').textContent,/нет данных за период прогноза/);
  assert.equal(view.rendered.at(-1).data[0][0],20);
  assert.ok(view.requests.every(request=>request.pathname!=='/api/comparison/frame'));
});

test('comparison lists archive names and coverage, including Copernicus with no matching hours',async()=>{
  const view = await viewer();
  const dropdown = view.get('archive');
  assert.deepEqual(dropdown.options.map(option=>option.label),[
    'Автоматически · 24 из 24 ч',
    'Amazon S3 · 24 из 24 ч',
    'Google ARCO · 6 из 24 ч',
    'Copernicus CDS · 0 из 24 ч'
  ]);
  const frames = view.requests.filter(request=>request.pathname==='/api/comparison/frame').length;
  dropdown.value='cds';
  dropdown.onchange();
  await settle();
  assert.match(view.get('status').textContent,/нет данных за период прогноза/);
  assert.equal(view.history.url,'/comparison?forecast=prediction&archive=cds');
  assert.equal(view.requests.filter(request=>request.pathname==='/api/comparison/frame').length,frames);
  assert.equal(view.rendered.at(-1).data[0][0],20);
});
