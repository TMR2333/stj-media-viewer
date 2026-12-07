// @ts-nocheck
// 语言服务全开以便补全；本文件暂不做类型检查，避免一堆红

const AMAP_TILES = [
    'https://webrd01.is.autonavi.com/appmaptile?lang=zh_cn&size=1&scale=1&style=8&x={x}&y={y}&z={z}',
    'https://webrd02.is.autonavi.com/appmaptile?lang=zh_cn&size=1&scale=1&style=8&x={x}&y={y}&z={z}',
    'https://webrd03.is.autonavi.com/appmaptile?lang=zh_cn&size=1&scale=1&style=8&x={x}&y={y}&z={z}',
    'https://webrd04.is.autonavi.com/appmaptile?lang=zh_cn&size=1&scale=1&style=8&x={x}&y={y}&z={z}',
];

//页面中的提示文字
const status = document.getElementById('statusText');
const show = (text) => {
    if (!status) return;
    status.style.display = '';
    status.textContent = text;
};

//引擎与地图实例
//引擎必须在模块级别声明：try 块里的 const 出了块就没了，后面建 Marker 要用它
/** @type {any} */
let maplibregl = null;
/** @type {import('./maplibre-gl').Map} */
let map = null;
let zoomThresholds = [];
let levelNames = [];

//导入引擎
try {
    maplibregl = await import('./maplibre-gl.mjs');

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
        //选点模式：点击地图把坐标回传给 WinUI
        map.on('click', (event) => {
            if (!pickMode) return;
            setPickMode(false);
            if (window.chrome && window.chrome.webview) {
                window.chrome.webview.postMessage({
                    type: 'picked',
                    lat: event.lngLat.lat,
                    lon: event.lngLat.lng
                });
            }
        });
        map.on('contextmenu', () => { if (pickMode) setPickMode(false); });
        document.addEventListener('keydown', (e) => { if (e.key === 'Escape' && pickMode) setPickMode(false); });
    });
} catch (error) {
    show('引擎加载失败 TAT：' + (error && error.message ? error.message : error));
}

//加载提示弹窗显隐控制
const loadingOverlay = document.querySelector('.container')
function hideLoading() {
    if (loadingOverlay) loadingOverlay.classList.add('hidden');
}
function showLoading() {
    if (loadingOverlay) loadingOverlay.classList.remove('hidden');
}

//接收 C# 推来的分层数据
if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener('message', (event) => {
        const data = event.data;
        if (!data || data.type !== 'levels' || !map) return;
        zoomThresholds = data.thresholds || [];
        levelNames = data.levelNames || [];
        drawAtlases(data.levels);   //地理分组键(level) 的前端概念是 图集(atlas)
    });
    window.chrome.webview.addEventListener('message', (event) => {
        const loadingMsg = event.data;
        if (!loadingMsg || loadingMsg.type !== 'loading') return;
        if (loadingMsg.done === true) hideLoading();
    });
}


let pickMode = false;
function setPickMode(on) {
    pickMode = !!on;
    if (map) map.getCanvas().style.cursor = pickMode ? 'crosshair' : '';
    show(pickMode ? '点击地图选择位置（右键或 Esc 取消）' : '');
}
if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener('message', (event) => {
        const data = event.data;
        if (!data) return;
        if (data.type === 'focus' && map) {
            map.flyTo({ center: [data.lon, data.lat], zoom: data.zoom || 13, duration: 700 });
        } else if (data.type === 'pickMode') {
            setPickMode(data.on === true);
        }
    });
}

const markers = new Map();      //assetId -> { marker, element }
//一屏最多显示多少个
const MAX_MARKERS = 200;
let allAtlases = [];
let currentLevelId = -1;


/** 获取指定缩放级别对应的图集组序号(0~5)
 *  参数：缩放级别 */
function getCurrentLevel(zoom) {
    for (let i = 0; i < zoomThresholds.length; i++) {
        if (zoom < zoomThresholds[i]) return i;
    }
    return 5;
}

/** 取当前视口范围，向外扩一点，避免边缘闪烁
 *  参数：外扩比例，0.15 表示扩大 15% */
function screenBox(paddingRatio) {
    const bounds = map.getBounds();
    //新旧版本 API 不同：有的有 pad()，有的只有四个 get 方法
    if (typeof bounds.pad === 'function') {
        const padded = bounds.pad(paddingRatio);
        return {
            west: padded.getWest(), east: padded.getEast(),
            south: padded.getSouth(), north: padded.getNorth()
        };
    }
    const west = bounds.getWest(), east = bounds.getEast();
    const south = bounds.getSouth(), north = bounds.getNorth();
    const dx = (east - west) * paddingRatio;
    const dy = (north - south) * paddingRatio;
    return { west: west - dx, east: east + dx, south: south - dy, north: north + dy };
}

/** 从一层图集点里筛出落在窗口内的
 *  参数：这一层的点数组 */
function AtlasInScreen(points) {
    if (!points || points.length === 0) return [];
    const box = screenBox(0.15);
    const visible = [];
    for (let i = 0; i < points.length; i++) {
        const point = points[i];
        if (point.lon < box.west || point.lon > box.east) continue;
        if (point.lat < box.south || point.lat > box.north) continue;
        visible.push(point);
    }
    return visible;
}

/** 建一个图集点并挂到地图上
 *  参数：单个图集对象 */
function addMarker(atlas) {
    //DOM元素
    const element = ((atlas) => {
        const element = document.createElement('div');
        element.className = 'atlas';
        element.innerHTML = `
        <div class="atlas-thumb-wrap">
            <img class="atlas-thumb" src="https://stjthumb/thumb/${atlas.assetId}?s=96" alt="">
            <span class="atlas-count">${atlas.count}</span>
        </div>
        <span class="atlas-name">${atlas.label || (atlas.count + ' 个素材')}</span>`;

        //缩略图加载失败：先轮换同组的其它素材，全都失败才显示占位图标
        const thumbImg = element.querySelector('.atlas-thumb');
        const thumbQueue = [atlas.assetId, ...(atlas.fallbackIds || [])]
            .filter((id, index, all) => id && all.indexOf(id) === index);
        let thumbIndex = 0;
        thumbImg.addEventListener('error', () => {
            thumbIndex++;
            if (thumbIndex < thumbQueue.length) {
                thumbImg.src = `https://stjthumb/thumb/${thumbQueue[thumbIndex]}?s=96`;
                return;
            }
            thumbImg.style.visibility = 'hidden';
            const wrap = thumbImg.parentElement;
            wrap.classList.add('empty');
            if (!wrap.querySelector('.atlas-fallback')) {
                const fallback = document.createElement('span');
                fallback.className = 'atlas-fallback';
                fallback.textContent = '▧';
                wrap.appendChild(fallback);
            }
        });

        //点击回调
        element.addEventListener('click', () => {
            console.log(`${atlas.assetId} ${atlas.label} ${atlas.lon},${atlas.lat}`)
            if (window.chrome && window.chrome.webview) {
                window.chrome.webview.postMessage({
                    type: 'openAtlas',
                    assetId: atlas.assetId,
                    label: atlas.label,
                    count: atlas.count,
                    lat: atlas.lat,
                    lon: atlas.lon,
                    key: atlas.key,
                    level: atlas.level
                });
            }
        });

        return element;
    })(atlas);

    const marker = new maplibregl.Marker({ element: element, anchor: 'bottom' })
        .setLngLat([atlas.lon, atlas.lat])
        .addTo(map);
    markers.set(atlas.assetId, { marker: marker, element: element });
}

/** 清空所有图集点 */
function clearMarkers() {
    for (const entry of markers.values()) entry.marker.remove();
    markers.clear();
}

/** 整批重建，换层时用
 *  参数：这一层要显示的点 */
function rebuildMarkers(points) {
    clearMarkers();
    const visible = points.slice(0, MAX_MARKERS);
    for (const point of visible) addMarker(point);
}

/** 增量刷新，同层时用：只增删视口边缘的
 *  参数：这一层要显示的点 */
function refreshMarkers(points) {
    const visible = points.slice(0, MAX_MARKERS);
    const keep = new Set(visible.map(p => p.assetId));

    //删掉出窗口的
    for (const [assetId, entry] of markers) {
        if (keep.has(assetId)) continue;
        entry.marker.remove();
        markers.delete(assetId);
    }

    //补上新进入的
    for (const point of visible) {
        if (markers.has(point.assetId)) continue;
        addMarker(point);
    }
}

/** 按当前缩放算出该显示哪一层，然后刷新 */
function calculateRenderedContent() {
    const level = getCurrentLevel(map.getZoom());
    const levelData = allAtlases.find(l => l.level === level);
    if (!levelData) return;

    const points = AtlasInScreen(levelData.points);

    if (level !== currentLevelId) {
        currentLevelId = level;
        rebuildMarkers(points);
    } else {
        refreshMarkers(points);
    }
}

/** 收到数据：存住并画第一屏
 *  参数：6 层图集数据 */
function drawAtlases(atlases) {
    allAtlases = atlases || [];
    currentLevelId = -1; 

    calculateRenderedContent();

    show('已加载：' + allAtlases.map(l => l.level + '层' + l.points.length + '个').join(' / '));
    setTimeout(() => { if (status) status.style.display = 'none'; }, 2500);
}



//动态加载（限制1秒10次刷新）
let lastRefresh = 0;
if (map) {
    map.on('move', () => {
        const now = Date.now();
        if (now - lastRefresh < 100) return;
        lastRefresh = now;
        calculateRenderedContent();
    });
    map.on('moveend', () => {
        lastRefresh = Date.now();
        calculateRenderedContent();
    });
}