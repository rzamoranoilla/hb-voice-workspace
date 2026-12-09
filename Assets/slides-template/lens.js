/*
 * LENS TRANSITION - used between EVERY pair of slides in the presentation.
 *
 * When you go to another slide, the slide that is on screen is photographed, and a circular glass "lens"
 * travels over it from LEFT to RIGHT. Inside the circle the red, green and blue channels are split
 * (chromatic distortion) and everything is slightly magnified; the colour-split axis rotates from 0 to 180
 * degrees while the lens travels. The picture fades to black while it travels, then the next slide appears
 * out of the black.
 *
 * It works on any slide you add to index.html (it photographs whatever HTML the slide holds, including live
 * WebGL backgrounds such as the grain gradient), so new slides get the transition automatically.
 * If WebGL isn't available (or the system asks for reduced motion) the slideshow uses a plain fade instead.
 *
 * Tweak the look here:
 */
var LENS = {
  overflow: 1.25,   // lens radius = this x half the slide height (1 = exactly slide height, 1.25 = spills past the top and bottom)
  amount: 9.6,      // how far the colour channels split apart at the edge of the lens, in pixels
  edge: 0.08,       // faint glass rim around the lens (0 = none)
  wipeSeconds: 2.0, // how long the lens takes to travel from the left edge to the right edge of the slide
  fadeStart: 0.5,   // the fade to black starts at this point of the animation (0.5 = halfway) and is complete at the end
  rotationDeg: 180, // how far the colour-split axis rotates while the lens travels, in degrees (starts at 0)
  rotationPeak: 1,  // the rotation is complete at this point of the animation (1 = at the very end)
  magnify: 1.12,    // little magnification at the centre of the lens (1 = none, 1.12 = 12% bigger)
  holdBlack: 0.12,  // seconds of pure black before the next slide appears
  revealSeconds: 0.6, // how long the next slide takes to appear out of the black
  onBack: true      // also use the lens when going back to the previous slide
};

(function () {
  var CW = 1920, CH = 1080;
  var stage = document.getElementById('stage');
  window.lensAvailable = false;
  if (!stage) return;
  if (window.matchMedia && matchMedia('(prefers-reduced-motion: reduce)').matches) return;

  var cv = document.createElement('canvas');
  var gl = cv.getContext('webgl', { antialias: true, alpha: false, premultipliedAlpha: false });
  if (!gl) return;

  function sh(type, src) {
    var s = gl.createShader(type); gl.shaderSource(s, src); gl.compileShader(s);
    if (!gl.getShaderParameter(s, gl.COMPILE_STATUS)) throw new Error(gl.getShaderInfoLog(s));
    return s;
  }
  var prog;
  try {
    prog = gl.createProgram();
    gl.attachShader(prog, sh(gl.VERTEX_SHADER,
      'attribute vec2 p; varying vec2 v; void main(){ v = p*0.5+0.5; gl_Position = vec4(p,0.,1.); }'));
    gl.attachShader(prog, sh(gl.FRAGMENT_SHADER, [
      'precision highp float;',
      'varying vec2 v;',
      'uniform sampler2D tex; uniform vec2 size; uniform vec2 center; uniform float R; uniform float amount; uniform float edge;',
      'uniform float angle; uniform float mag; uniform float blackout;',
      'vec2 toUV(vec2 q){ return vec2(q.x/size.x, 1.0 - q.y/size.y); }',
      'void main(){',
      '  vec2 p = vec2(v.x*size.x, (1.0 - v.y)*size.y);',
      '  vec2 d = p - center;',
      '  float r = length(d) / R;',                                    // 0 = centre of the lens, 1 = its rim
      '  float inside = 1.0 - smoothstep(0.985, 1.0, r);',
      '  float dome = max(0.0, 1.0 - r*r);',
      '  float k = 1.0 + (mag - 1.0) * dome;',                         // little magnification, strongest in the middle
      '  vec2 pm = center + d / k;',
      '  vec2 dir = vec2(cos(angle), -sin(angle));',                   // axis of the colour split (rotates during the animation)
      '  float sh = amount * inside * (0.35 + 0.65*min(r, 1.0));',     // colour split grows towards the rim, like a real lens
      '  float cr = texture2D(tex, toUV(pm - dir*sh)).r;',
      '  float cg = texture2D(tex, toUV(pm)).g;',
      '  float cb = texture2D(tex, toUV(pm + dir*sh)).b;',
      '  vec3 col = vec3(cr, cg, cb);',
      '  float rim = 1.0 - smoothstep(0.0, 0.012, abs(r - 1.0));',     // faint glass edge
      '  col *= 1.0 - edge * rim;',
      '  col *= 1.0 - blackout;',                                      // fade to black
      '  gl_FragColor = vec4(col, 1.0);',
      '}'].join('\n')));
    gl.linkProgram(prog);
    if (!gl.getProgramParameter(prog, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(prog));
  } catch (e) { return; }

  gl.useProgram(prog);
  var buf = gl.createBuffer();
  gl.bindBuffer(gl.ARRAY_BUFFER, buf);
  gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 1, -1, -1, 1, 1, 1]), gl.STATIC_DRAW);
  var loc = gl.getAttribLocation(prog, 'p');
  gl.enableVertexAttribArray(loc);
  gl.vertexAttribPointer(loc, 2, gl.FLOAT, false, 0, 0);
  var tex = gl.createTexture();
  gl.bindTexture(gl.TEXTURE_2D, tex);
  gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, true);
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
  var U = {};
  ['size', 'center', 'R', 'amount', 'edge', 'angle', 'mag', 'blackout'].forEach(function (n) { U[n] = gl.getUniformLocation(prog, n); });

  cv.style.cssText = 'position:absolute;left:0;top:0;width:' + CW + 'px;height:' + CH + 'px;z-index:50;pointer-events:none;display:none;opacity:1;';
  stage.appendChild(cv);

  // ---------- photograph a slide (any HTML) into a 2D canvas ----------
  function photograph(slide) {
    return new Promise(function (resolve, reject) {
      var sr = slide.getBoundingClientRect();
      var k = sr.width / CW || 1;                                   // how much the stage is scaled on screen
      var S = Math.min(2, Math.max(1, Math.ceil(k * (window.devicePixelRatio || 1))));   // sharper photo on big screens
      var c = document.createElement('canvas');
      c.width = CW * S; c.height = CH * S;
      var ctx = c.getContext('2d');
      ctx.scale(S, S);
      var cs = getComputedStyle(slide);
      ctx.fillStyle = cs.backgroundColor; ctx.fillRect(0, 0, CW, CH);
      // live canvases (e.g. the WebGL grain gradient) cannot be photographed as HTML: copy them in directly, below the content
      var srcCanvases = Array.prototype.slice.call(slide.querySelectorAll('canvas'));
      srcCanvases.forEach(function (src) {
        var r = src.getBoundingClientRect();
        var pr = src.parentNode.getBoundingClientRect(), pbg = getComputedStyle(src.parentNode).backgroundColor;   // colour behind the canvas
        if (pbg && pbg !== 'rgba(0, 0, 0, 0)' && pbg !== 'transparent') { ctx.fillStyle = pbg; ctx.fillRect((pr.left - sr.left) / k, (pr.top - sr.top) / k, pr.width / k, pr.height / k); }
        try { ctx.drawImage(src, (r.left - sr.left) / k, (r.top - sr.top) / k, r.width / k, r.height / k); } catch (e) {}
      });
      // the rest of the slide: HTML -> SVG foreignObject -> image
      var clone = slide.cloneNode(true);
      Array.prototype.forEach.call(clone.querySelectorAll('canvas'), function (n) {
        n.parentNode.style.background = 'transparent'; n.parentNode.removeChild(n);   // the canvas and the colour behind it are drawn separately, below
      });
      clone.removeAttribute('id');
      clone.style.cssText += ';opacity:1;visibility:visible;transition:none;background:transparent;position:absolute;left:0;top:0;';
      var css = Array.prototype.map.call(document.querySelectorAll('style'), function (s) { return s.textContent; }).join('\n');
      css = css.replace(/url\(\s*["']?(fonts\/[^"')]+)["']?\s*\)/g, function (m, p) {
        var d = window.__FONTS && window.__FONTS[p.split('/').pop()];
        return d ? 'url("' + d + '")' : m;
      });
      var wrap = document.createElement('div');
      var st = document.createElement('style'); st.textContent = css;
      wrap.appendChild(st); wrap.appendChild(clone);
      var xml = new XMLSerializer().serializeToString(wrap);
      var svg = '<svg xmlns="http://www.w3.org/2000/svg" width="' + CW * S + '" height="' + CH * S + '" viewBox="0 0 ' + CW + ' ' + CH + '">' +
        '<foreignObject x="0" y="0" width="' + CW + '" height="' + CH + '">' + xml + '</foreignObject></svg>';
      var img = new Image();
      img.onload = function () {
        try { ctx.setTransform(1, 0, 0, 1, 0, 0); ctx.drawImage(img, 0, 0, CW * S, CH * S); resolve({ canvas: c, S: S }); }
        catch (e) { reject(e); }
      };
      img.onerror = function () { reject(new Error('could not photograph the slide')); };
      img.src = 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(svg);
    });
  }

  // ---------- drawing ----------
  var travel = 0, angle = 0, fade = 0;
  function render() {
    var R = (CH / 2) * LENS.overflow;
    var startX = -R - 20, endX = CW + R + 20;                       // fully off-screen at both ends
    gl.viewport(0, 0, cv.width, cv.height);
    gl.uniform2f(U.size, CW, CH);
    gl.uniform2f(U.center, startX + (endX - startX) * travel, CH / 2);
    gl.uniform1f(U.R, R);
    gl.uniform1f(U.amount, LENS.amount);
    gl.uniform1f(U.edge, LENS.edge);
    gl.uniform1f(U.angle, angle);
    gl.uniform1f(U.mag, LENS.magnify);
    gl.uniform1f(U.blackout, fade);
    gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
  }
  function ease(x) { return 0.5 - 0.5 * Math.cos(Math.PI * x); }   // gentle start and finish
  function tilt(k) {
    var s = k < LENS.rotationPeak ? ease(k / LENS.rotationPeak) : 1;
    return LENS.rotationDeg * Math.PI / 180 * s;
  }
  function fadeAt(k) {
    var t = Math.max(0, Math.min(1, (k - LENS.fadeStart) / (1 - LENS.fadeStart)));
    return t * t * (3 - 2 * t);
  }
  function seek(k) { travel = ease(k); angle = tilt(k); fade = fadeAt(k); render(); }

  var busy = false, raf = 0, timers = [], onBlackCb = null, onEndCb = null, blackDone = false, ended = false;
  function later(fn, ms) { var t = setTimeout(fn, ms); timers.push(t); }

  function loadPhoto(p) {
    var size = p.canvas.width + 'x' + p.canvas.height;
    if (cv.width !== p.canvas.width || cv.height !== p.canvas.height) { cv.width = p.canvas.width; cv.height = p.canvas.height; }
    gl.bindTexture(gl.TEXTURE_2D, tex);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, p.canvas);   // throws if the photo is not allowed (then we fall back)
  }

  function reveal() {                         // black -> next slide appears
    if (blackDone) return;
    blackDone = true;
    onBlackCb && onBlackCb();
    cv.style.transition = 'opacity ' + LENS.revealSeconds + 's ease';
    cv.style.opacity = '0';
    later(finish, LENS.revealSeconds * 1000 + 60);
  }
  function finish() {
    if (ended) return;
    ended = true; busy = false;
    cv.style.display = 'none'; cv.style.transition = 'none'; cv.style.opacity = '1';
    var cb = onEndCb; onBlackCb = onEndCb = null;
    cb && cb();
  }
  function frame(now) {
    var k = Math.min(1, ((now - t0) / 1000) / LENS.wipeSeconds);
    seek(k);
    if (k < 1) raf = requestAnimationFrame(frame);
    else later(reveal, LENS.holdBlack * 1000);
  }
  var t0 = 0;

  // lensPlay(slideEl, onBlack, onEnd): plays the transition over slideEl. onBlack() is called when the screen is
  // fully black (switch to the next slide there). Returns false when the lens can't be used (caller does a normal fade).
  window.lensPlay = function (slide, onBlack, onEnd) {
    if (busy) return true;
    busy = true; ended = false; blackDone = false; onBlackCb = onBlack; onEndCb = onEnd;
    var failed = false;
    photograph(slide).then(function (p) {
      if (!busy) return;
      loadPhoto(p);
      travel = 0; angle = 0; fade = 0; render();
      cv.style.transition = 'none'; cv.style.opacity = '1'; cv.style.display = 'block';
      t0 = performance.now();
      raf = requestAnimationFrame(function (now) { t0 = now; frame(now); });
    }).catch(function () {
      // could not photograph (old browser, blocked image...): plain fade to black instead
      if (!busy) return;
      failed = true;
      cv.style.display = 'none';
      onBlackCb && onBlackCb();
      later(finish, 50);
    });
    return true;
  };
  window.lensBusy = function () { return busy; };
  // Skip: jump straight to the next slide (used when you click during the animation)
  window.lensSkip = function () {
    if (!busy) return;
    cancelAnimationFrame(raf);
    timers.forEach(clearTimeout); timers = [];
    if (cv.style.display === 'none') { finish(); return; }
    seek(1);
    blackDone = true; onBlackCb && onBlackCb();
    finish();
  };
  // Debug helper: show the animation of the given slide frozen at point k (0..1)
  window.lensSeek = function (slide, k) {
    return photograph(slide).then(function (p) { loadPhoto(p); cv.style.display = 'block'; cv.style.opacity = '1'; seek(k); });
  };
  window.lensHide = function () { cv.style.display = 'none'; };
  window.lensAvailable = true;
})();
