window.meteoPrecipitationMap = (() => {
  const world = [-180, 180, -90, 90];
  const thresholds = [[0,'#edf5fa'],[.1,'#bee8ed'],[.5,'#61c9ae'],[1,'#3d9bd3'],
    [2,'#4865bd'],[5,'#8b4ca8'],[10,'#cf6896'],[20,'#e6a34b']];

  function colorscale(maximum) {
    const colors = thresholds.filter(([value]) => value < maximum).map(([value, color]) => [value / maximum, color]);
    colors.push([1, (thresholds.find(([value]) => value >= maximum) || thresholds.at(-1))[1]]);
    return colors;
  }

  function coastlines(data) {
    const longitude = [], latitude = [];
    for (const geometry of data.geometries) {
      const polygons = geometry.type === 'Polygon' ? [geometry.coordinates] : geometry.coordinates;
      for (const polygon of polygons) for (const ring of polygon) {
        let previous = null;
        for (const [lon, lat] of ring) {
          if (previous !== null && Math.abs(lon - previous) > 180) { longitude.push(null); latitude.push(null); }
          longitude.push(lon); latitude.push(lat); previous = lon;
        }
        longitude.push(null); latitude.push(null);
      }
    }
    return {longitude, latitude};
  }

  function hover(unit) {
    return '%{y:.2f}°N, %{x:.2f}°E<br>%{z:.4f} ' + unit + '<extra></extra>';
  }

  function traces(grid, outline, rows, unit) {
    return [
      {type:'heatmap', x:grid.longitude, y:grid.latitude, z:rows, coloraxis:'coloraxis',
        zsmooth:false, connectgaps:false, hoverongaps:false, hovertemplate:hover(unit)},
      {type:'scatter', x:outline.longitude, y:outline.latitude, mode:'lines',
        line:{color:'#49556b',width:.8}, hoverinfo:'skip', showlegend:false}
    ];
  }

  function layout(bounds, unit) {
    const axis = (minimum, maximum) => ({visible:false, range:[minimum,maximum], domain:[0,1],
      minallowed:minimum, maxallowed:maximum});
    return {
      font:{family:'Segoe UI, Arial'}, dragmode:'pan', uirevision:'keep-map-zoom',
      paper_bgcolor:'#ffffff', plot_bgcolor:'#edf5fa',
      margin:{l:8,r:68,t:4,b:4},
      coloraxis:{cmin:0,cmax:50,colorscale:colorscale(50),
        colorbar:{title:{text:unit,font:{size:10}},thickness:9,len:.82,outlinewidth:0}},
      xaxis:axis(bounds[0],bounds[1]), yaxis:axis(bounds[2],bounds[3])
    };
  }

  return {world, colorscale, coastlines, hover, traces, layout};
})();
