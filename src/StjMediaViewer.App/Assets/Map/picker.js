// 地图选点页：MapLibre + 高德栅格底图，点击地图回传经纬度（GCJ-02）
// @ts-nocheck

const TILES = [
    'https://webrd01.is.autonavi.com/appmaptile?lang=zh_cn&size=1&scale=1&style=8&x={x}&y={y}&z={z}',
    'https://webrd02.is.autonavi.com/appmaptile?lang=zh_cn&size=1&scale=1&style=8&x={x}&y={y}&z={z}',
    'https://webrd03.is.autonavi.com/appmaptile?lang=zh_cn&size=1&scale=1&style=8&x={x}&y={y}&z={z}',
    'https://webrd04.is.autonavi.com/appmaptile?lang=zh_cn&size=1&scale=1&style=8&x={x}&y={y}&z={z}',
];

let map = null;
let maplibregl = null;
let marker = null;
let picked = null;

function post(payload) {
    if (window.chrome && window.chrome.webview) {
        window.chrome.webview.postMessage(payload);
    }
}

let popup = null;

function setPoint(lat, lon, notify, label) {
    picked = { lat, lon };
    if (!map) return;
    if (!marker) {
        const el = document.createElement('div');
        el.style.cssText = 'font-size:22px;line-height:1;cursor:pointer;filter:drop-shadow(0 2px 3px rgba(0,0,0,.5))';
        el.textContent = '📍';
        marker = new maplibregl.Marker({ element: el, anchor: 'bottom' }).setLngLat([lon, lat]).addTo(map);
    } else {
        marker.setLngLat([lon, lat]);
    }
    if (!popup) {
        popup = new maplibregl.Popup({ offset: 26, closeButton: false, className: 'pick-popup' });
    }
    if (label) {
        popup.setLngLat([lon, lat]).setText(label).addTo(map);
    } else {
        popup.remove();
    }
    map.flyTo({ center: [lon, lat], zoom: Math.max(map.getZoom(), 14), duration: 500 });
    if (notify) post({ type: 'picked', lat, lon, label: label || '' });
}

try {
    maplibregl = await import('./maplibre-gl.mjs');
    map = new maplibregl.Map({
        container: 'map',
        style: {
            version: 8,
            sources: {
                amap: {
                    type: 'raster',
                    tiles: TILES,
                    tileSize: 256,
                    attribution: '© 高德地图'
                }
            },
            layers: [{ id: 'amap', type: 'raster', source: 'amap' }]
        },
        center: [116.397, 39.908],
        zoom: 11
    });

    map.on('load', () => post({ type: 'ready' }));
    map.on('click', (e) => {
        const { lat, lng } = e.lngLat;
        setPoint(lat, lng, true, '');
    });

    if (window.chrome && window.chrome.webview) {
        window.chrome.webview.addEventListener('message', (event) => {
            const data = event.data;
            if (!data) return;
            if (data.type === 'focus' && map) {
                map.flyTo({ center: [data.lon, data.lat], zoom: data.zoom || 14, duration: 600 });
            } else if (data.type === 'setPoint') {
                setPoint(data.lat, data.lon, true, data.label || '');
            }
        });
    }
} catch (e) {
    console.error(e);
}