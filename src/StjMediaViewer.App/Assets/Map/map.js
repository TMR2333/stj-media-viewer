const AMAP_TILES = [
    'https://webrd01.is.autonavi.com/appmaptile?lang=zh_cn&size=1&scale=1&style=8&x={x}&y={y}&z={z}',
    'https://webrd02.is.autonavi.com/appmaptile?lang=zh_cn&size=1&scale=1&style=8&x={x}&y={y}&z={z}',
    'https://webrd03.is.autonavi.com/appmaptile?lang=zh_cn&size=1&scale=1&style=8&x={x}&y={y}&z={z}',
    'https://webrd04.is.autonavi.com/appmaptile?lang=zh_cn&size=1&scale=1&style=8&x={x}&y={y}&z={z}',
];

//页面中的提示文字
const status = document.getElementById('status');
const show = (text) => {
    if (!status) return;
    status.style.display = '';
    status.textContent = text;
};

//地图实例
let map = null;
let zoomThresholds = [];
let levelNames = [5][0];

try {
    //导入引擎
    const maplibregl = await import('./maplibre-gl.mjs');

    map = new maplibregl.Map({
        container: 'map',
        style: {
            version: 8,
            sources: {
                amap: {
                    type: 'raster',
                    tiles: AMAP_TILES,
                    tileSize: 256,
                    minzoom: 3,
                    maxzoom: 18,
                    attribution: '© 高德地图'
                }
            },
            layers: [{ id: 'amap', type: 'raster', source: 'amap' }]   //底图图层
        },
        center: [114.5146, 38.0455],
        zoom: 15,
        attributionControl: false,
        fadeDuration: 0
    });

    //地图报错时显示在页面上
    map.on('error', (e) => {
        show('地图出错：' + (e && e.error && e.error.message ? e.error.message : '未知'));
    });

    //底图加载完后，通知C#推数据
    map.on('load', () => {
        show('底图已就绪，等待素材…');
        if (window.chrome && window.chrome.webview) {
            window.chrome.webview.postMessage({ type: 'ready' });
        }
    });
} catch (error) {
    //引擎导入失败
    show('引擎加载失败 TAT：' + (error && error.message ? error.message : error));
}

//⑤ 接收 C# 推来的分层数据
if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener('message', (event) => {
        const data = event.data;
        if (!data || data.type !== 'levels' || !map) return;
        zoomThresholds = data.thresholds || []
        levelNames = data.levelNames || [5][0]
        drawLevels(data.levels);
    });
}

//把每层数据画成圆点 + 数字
function drawLevels(levels) {
    for (const level of levels) {
        const sourceId = 'lv' + level.level;

        //转GeoJSON格式
        const geojson = {
            type: 'FeatureCollection',
            features: level.points.map((p) => ({
                type: 'Feature',
                geometry: { type: 'Point', coordinates: [p.lon, p.lat] },
                properties: { count: p.count, label: p.label }
            }))
        };

        if (map.getSource(sourceId)) {
            map.getSource(sourceId).setData(geojson);
            continue;
        }

        map.addSource(sourceId, { type: 'geojson', data: geojson });

        //minzoom/maxzoom 决定这一层在哪个缩放区间显示，缩放时由 MapLibre 自动切换
        map.addLayer({
            id: sourceId + '-circle',
            type: 'circle',
            source: sourceId,
            minzoom: level.minzoom,
            maxzoom: level.maxzoom,
            paint: {
                'circle-radius': 20,
                'circle-color': '#4c8bf5',
                'circle-opacity': 1,
                'circle-stroke-color': '#ffffff',
                'circle-stroke-width': 3
            }
        });

        //数字
        map.addLayer({
            id: sourceId + '-text',
            type: 'symbol',
            source: sourceId,
            minzoom: level.minzoom,
            maxzoom: level.maxzoom,
            layout: {
                'text-field': ['to-string', ['get', 'count']],
                'text-size': 20,
                'text-allow-overlap': true,
                'text-ignore-placement': true
            },
            paint: { 'text-color': '#ffffff' }
        });
    }

    //底部提示
    show('已加载：' + levels.map((l) => l.level + '层' + l.points.length + '个').join(' / '));
    setTimeout(() => { if (status) status.style.display = 'none'; }, 2500);


    map.on('zoomend', () => {
        const zoom = map.getZoom();
        const mpp = 156543.03392 * Math.cos(map.getCenter().lat * Math.PI / 180) / Math.pow(2, zoom);
        const level = ((zoom)=>{
            for (let i = 0; i < zoomThresholds.length; i++){
                if (zoom < zoomThresholds[i]) return i;
            }
            return 5;
        })(zoom);
        console.log(`缩放级别：${zoom} 缩放（米/像素）${mpp} 分组：${level} 分组键：${levelNames[level]}`)
    })
}