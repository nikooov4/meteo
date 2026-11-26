using System.Text.Json;

namespace MeteoBridge.Era5;

internal static class MapPage
{
    public static string Create(PlaybackView view, string root)
    {
        var first = Era5Index.Iso(view.Start);
        var end = Era5Index.Iso(view.End);
        var info = new
        {
            bbox = new[] { -180d, 180, -90, 90 }, intervals = new[] { new[] { first, end } },
            origin = "original", label = "Архивы осадков", grid_shape = new[] { view.FirstGrid.Latitude.Length, view.FirstGrid.Longitude.Length },
            member = 0, archive_api = "/map-playback/all", grid_api = "/map-playback/all/grid",
            first_hour = 0, manifest_sha256 = view.Sha, downloads_available = true, priority_available = true,
            initial_selection = view.Selection()
        };
        var path = Path.Combine(root, "web", "map_viewer.html");
        var template = File.ReadAllText(File.Exists(path) ? path : Path.Combine(AppContext.BaseDirectory, "Assets", "map_viewer.html"));
        var plot = """
            <div id="era5-plot"></div>
            <script src="/plotly.min.js"></script>
            <script>
            document.addEventListener('DOMContentLoaded', async () => {
              try {
                const [grid, land] = await Promise.all([
                  fetch(window.meteoMapInfo.grid_api).then(response => response.json()),
                  fetch('/land.json').then(response => response.json())
                ]);
                const style = window.meteoPrecipitationMap;
                const units = 'мм за час';
                const plot = document.getElementById('era5-plot');
                const layout = style.layout(window.meteoMapInfo.bbox, units);
                layout.title = {text:'Осадки · LSP',font:{size:15},x:.01};
                layout.margin.t = 62;
                const rows = grid.latitude.map(() => grid.longitude.map(() => null));
                await Plotly.newPlot(plot,style.traces(grid,style.coastlines(land),rows,units),layout,
                  {displayModeBar:false,responsive:false,scrollZoom:true,doubleClick:false});
                window.initMeteoMap(plot);
              } catch(error) { document.getElementById('map-status').textContent=error.message; }
            }, {once:true});
            </script>
            """;
        return template.Replace("__MAP_INFO_JSON__", JsonSerializer.Serialize(info)).Replace("<!-- MAP_PLOT -->", plot);
    }
}
