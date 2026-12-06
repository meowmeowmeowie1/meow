// Talks to ACT's OverlayPlugin: inside an ACT overlay (OverlayPluginApi), or over OverlayPlugin's
// WebSocket server when the page is opened with ?OVERLAY_WS=ws://127.0.0.1:10501/ws.
// window.OverlayApi = { on(type, fn), start(), call(msg) -> Promise, mode, ready (Promise, resolves once connected) }
(function () {
  'use strict';
  const subscribers = {};
  let queue = [];
  let send = null;
  let started = false;
  let mode = 'waiting';
  let markReady;
  const ready = new Promise(resolve => { markReady = resolve; });

  function dispatch(msg) {
    if (!msg || !msg.type) return;
    for (const fn of subscribers[msg.type] || []) {
      try { fn(msg); } catch (e) { console.error(e); }
    }
  }

  function flush() {
    const q = queue;
    queue = null;
    for (const [msg, done] of q) send(msg, done);
  }

  const params = new URLSearchParams(location.search);
  const wsUrl = params.get('OVERLAY_WS') || (params.get('HOST_PORT') ? params.get('HOST_PORT').replace(/\/?$/, '/ws') : null);

  if (wsUrl) {
    mode = 'websocket';
    let ws = null;
    let seq = 0;
    const pending = {};
    send = (msg, done) => {
      if (!ws || ws.readyState !== 1) { (queue = queue || []).push([msg, done]); return; }
      if (done) { msg = Object.assign({ rseq: ++seq }, msg); pending[msg.rseq] = done; }
      ws.send(JSON.stringify(msg));
    };
    const connect = () => {
      ws = new WebSocket(wsUrl);
      ws.onopen = () => {
        markReady();
        if (queue) flush();
        // Re-subscribe after a reconnect.
        if (started) send({ call: 'subscribe', events: Object.keys(subscribers) });
      };
      ws.onmessage = ev => {
        let msg;
        try { msg = JSON.parse(ev.data); } catch (e) { return; }
        if (msg.rseq !== undefined && pending[msg.rseq]) {
          const done = pending[msg.rseq];
          delete pending[msg.rseq];
          done(msg);
          return;
        }
        dispatch(msg);
      };
      ws.onclose = () => { queue = queue || []; setTimeout(connect, 2000); };
    };
    connect();
  } else {
    send = (msg, done) => {
      if (queue) { queue.push([msg, done]); return; }
      window.OverlayPluginApi.callHandler(JSON.stringify(msg), done ? data => {
        let parsed = null;
        try { parsed = data == null ? null : (typeof data === 'string' ? JSON.parse(data) : data); } catch (e) { parsed = null; }
        done(parsed);
      } : undefined);
    };
    const began = Date.now();
    const wait = () => {
      if (window.OverlayPluginApi && window.OverlayPluginApi.ready) {
        mode = 'act';
        window.__OverlayCallback = dispatch;
        flush();
        markReady();
        return;
      }
      // Opened in a plain browser: nothing will ever answer (the demo still works).
      if (Date.now() - began > 3000 && mode === 'waiting') mode = 'browser';
      setTimeout(wait, 100);
    };
    wait();
  }

  window.OverlayApi = {
    get mode() { return mode; },
    ready,
    on(type, fn) {
      (subscribers[type] = subscribers[type] || []).push(fn);
      if (started) send({ call: 'subscribe', events: [type] });
    },
    start() {
      started = true;
      send({ call: 'subscribe', events: Object.keys(subscribers) });
    },
    call(msg) {
      return new Promise(resolve => {
        let settled = false;
        const finish = v => { if (!settled) { settled = true; resolve(v); } };
        send(msg, finish);
        setTimeout(() => finish(null), 5000); // never hang on a handler that does not answer
      });
    },
  };
})();
