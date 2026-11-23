const AMAP_TILES = [
    'https://webrd01.is.autonavi.com/appmaptile?lang=zh_cn&size=1&scale=1&style=8&x={x}&y={y}&z={z}',
    'https://webrd02.is.autonavi.com/appmaptile?lang=zh_cn&size=1&scale=1&style=8&x={x}&y={y}&z={z}',
    'https://webrd03.is.autonavi.com/appmaptile?lang=zh_cn&size=1&scale=1&style=8&x={x}&y={y}&z={z}',
    'https://webrd04.is.autonavi.com/appmaptile?lang=zh_cn&size=1&scale=1&style=8&x={x}&y={y}&z={z}',
];

const status = document.getElementById('status');
const show = (text) => { if (status) status.textContent = text; };

try {
    const maplibregl = await import('./maplibre-gl.mjs');

    const map = new maplibregl.Map({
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
            layers: [
                { id: 'amap', type: 'raster', source: 'amap' }
            ]
        },
        center: [114.5146, 38.0455],
        zoom: 15,
        attributionControl: false,
        fadeDuration: 0
    });

    map.on('load', () => {
        show('底图已就绪（缩放 ' + map.getZoom().toFixed(1) + '）');
        setTimeout(() => { if (status) status.style.display = 'none'; }, 1500);
    });

    map.on('error', (e) => {
        show('地图出错：' + (e && e.error && e.error.message ? e.error.message : '未知'));
    });
} catch (error) {
    show('引擎没加载出来：' + (error && error.message ? error.message : error));
}