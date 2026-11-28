/*
 * The home page's Christmas hero (board d-christmas, "the carol garland"). Loaded by web-site/index.html only when
 * assets/season.js says Christmas is on (the admin console's System › Feature flags › christmas, or an admin's preview),
 * so no one downloads it the rest of the year and no other page loads it.
 *
 * It dresses the hero as a winter night (assets/season-hero.css) and says it shorter ("Hum a carol. Get the solfa."),
 * hangs the opening of Joy to the World (d' t l s f m r d, D major, each note at its place on the staff, as the solfa
 * engine names them) on a garland of five staff lines as glass baubles, drawn in 3D by one WebGL2 canvas with snow in
 * depth and a few far lights; the lines, the stars, the hills and the pines are an SVG under it. No library.
 * Without WebGL2 the SVG draws the baubles too, shaded flat. With reduced motion the canvas draws one still frame and
 * nothing moves. The canvas stops drawing while the hero is off screen or the tab is hidden.
 */
(function () {
  if (window.NfSeasonHero) return;
  window.NfSeasonHero = true;
  var hero = document.querySelector(".hero");
  if (!hero) return;
  var CSS = "/assets/season-hero.css?v=2";
  var CAP = "/assets/practice-art/season-cap.svg?v=1";

  var NOTES = [["d'", 7], ["t", 6], ["l", 5], ["s", 4], ["f", 3], ["m", 2], ["r", 1], ["d", 0]];
  // glass colours: ice, frost white, pine, candle; ice and pine again
  var GLASS = [[0.30, 0.52, 1.0], [0.86, 0.91, 1.0], [0.10, 0.58, 0.40], [0.98, 0.84, 0.60], [0.22, 0.44, 0.98], [0.90, 0.94, 1.0], [0.08, 0.52, 0.36], [0.98, 0.86, 0.64]];
  var INK = [[0.04, 0.07, 0.19], [0.04, 0.07, 0.19], [0.97, 0.98, 1.0], [0.04, 0.07, 0.19], [0.97, 0.98, 1.0], [0.04, 0.07, 0.19], [0.97, 0.98, 1.0], [0.04, 0.07, 0.19]];

  function rng(seed) { var a = seed >>> 0; return function () { a = (a + 0x6d2b79f5) >>> 0; var t = Math.imul(a ^ (a >>> 15), a | 1); t ^= t + Math.imul(t ^ (t >>> 7), t | 61); return ((t ^ (t >>> 14)) >>> 0) / 4294967296; }; }

  /** Where everything sits, for a hero W × H (CSS px): the garland's lines and each bauble's place on the staff. */
  function layout(W, H) {
    var phone = W < 700;
    var top = phone ? 20 : 26, sag = phone ? 30 : 56, gap = phone ? 12 : 17;
    var y = function (x, line) { var t = x / W; return top + line * gap + sag * 4 * t * (1 - t); };
    var x0 = W * (phone ? 0.09 : 0.18), x1 = W * (phone ? 0.91 : 0.82), rad = phone ? 18 : 31;
    var baubles = NOTES.map(function (n, k) {
      var x = x0 + (x1 - x0) * k / (NOTES.length - 1);
      return { k: k, syl: n[0], x: x, cy: y(x, 4) - (n[1] - 1) * gap / 2, hook: y(x, 0) - 2, r: rad };
    });
    return { phone: phone, y: y, gap: gap, baubles: baubles };
  }

  // ── WebGL2 ──────────────────────────────────────────────────────────────
  var VS = "#version 300 es\n" +
    "layout(location=0) in vec2 corner;\n" +
    "layout(location=1) in vec4 posSize;\n" +   // centre xy (px), half size xy (px)
    "layout(location=2) in vec4 color;\n" +
    "layout(location=3) in vec4 extra;\n" +     // mode, rotation, letter, spin
    "uniform vec2 view;\n" +
    "out vec2 uv; out vec4 col; out vec4 ex;\n" +
    "void main(){ float c=cos(extra.y), s=sin(extra.y); vec2 p=corner*posSize.zw; p=vec2(c*p.x-s*p.y, s*p.x+c*p.y)+posSize.xy;\n" +
    " uv=corner; col=color; ex=extra; gl_Position=vec4(p.x/view.x*2.0-1.0, 1.0-p.y/view.y*2.0, 0.0, 1.0); }";
  var FS = "#version 300 es\nprecision highp float;\n" +
    "in vec2 uv; in vec4 col; in vec4 ex; out vec4 o;\n" +
    "uniform sampler2D letters; uniform float cells;\n" +
    "vec3 env(vec3 r){ float h=r.y*0.5+0.5; vec3 sky=mix(vec3(0.03,0.05,0.13), vec3(0.20,0.30,0.62), smoothstep(0.35,1.0,h));\n" +
    "  sky+=vec3(1.0,0.86,0.62)*0.9*smoothstep(0.86,0.98,dot(r,normalize(vec3(-0.55,0.55,0.62))));\n" +   // a warm window
    "  sky+=vec3(0.16,0.55,0.40)*0.35*smoothstep(0.2,-0.4,r.y); return sky; }\n" +
    "void main(){ float mode=ex.x; float d=length(uv);\n" +
    " if(mode<0.5){ float a=col.a*(1.0-smoothstep(ex.z,1.0,d)); o=vec4(col.rgb*a,a); return; }\n" +            // soft disc
    " if(mode<1.5){ o=vec4(col.rgb*col.a,col.a); return; }\n" +                                                  // flat (string)
    " if(mode<2.5){ float x=uv.x; vec3 n=normalize(vec3(x,0.0,sqrt(max(0.0,1.0-x*x))));\n" +                       // silver cap
    "   float l=max(dot(n,normalize(vec3(-0.5,0.3,0.8))),0.0); float sp=pow(l,24.0);\n" +
    "   vec3 c=vec3(0.55,0.60,0.70)*(0.35+0.65*l)+sp*0.9; float ridge=0.08*step(0.6,fract(uv.y*2.5));\n" +
    "   o=vec4(c-ridge,1.0); return; }\n" +
    " float aa=fwidth(d)*1.5; float edge=1.0-smoothstep(1.0-aa,1.0,d); if(edge<=0.0) discard;\n" +                 // the bauble
    " vec2 q=uv; vec3 n=vec3(q.x,-q.y,sqrt(max(0.0,1.0-dot(q,q)))); vec3 V=vec3(0.0,0.0,1.0);\n" +
    " vec3 L=normalize(vec3(-0.55,0.62,0.75)); vec3 H=normalize(L+V);\n" +
    " float diff=max(dot(n,L),0.0); float spec=pow(max(dot(n,H),0.0),90.0)*1.6+pow(max(dot(n,H),0.0),10.0)*0.14;\n" +
    " float fres=pow(1.0-n.z,2.6); vec3 r=reflect(-V,n);\n" +
    " vec3 base=col.rgb; vec3 c=base*(0.22+0.95*diff)+env(r)*(0.08+0.8*fres)+vec3(spec);\n" +
    " c+=base*0.28*smoothstep(0.55,1.0,d)*max(-n.x*0.6+n.y*-0.4,0.0);\n" +                                         // light through the glass
    " float lon=atan(n.x,n.z)+ex.w; float lat=asin(clamp(n.y,-1.0,1.0));\n" +
    " vec2 tuv=vec2(lon/1.25+0.5, 0.5-lat/1.25);\n" +
    " if(tuv.x>0.0&&tuv.x<1.0&&tuv.y>0.0&&tuv.y<1.0&&n.z>0.05){ vec4 t=texture(letters, vec2((ex.z+tuv.x)/cells, tuv.y));\n" +
    "   vec3 ink=t.rgb; c=mix(c, ink*(0.55+0.45*diff)+vec3(spec*0.5), t.a*smoothstep(0.05,0.35,n.z)); }\n" +
    " o=vec4(c*edge,edge); }";

  function compile(gl, type, src) { var s = gl.createShader(type); gl.shaderSource(s, src); gl.compileShader(s); if (!gl.getShaderParameter(s, gl.COMPILE_STATUS)) throw new Error(gl.getShaderInfoLog(s)); return s; }

  function letterAtlas(gl, inks) {
    var cell = 96, c = document.createElement("canvas");
    c.width = cell * NOTES.length; c.height = cell;
    var x = c.getContext("2d");
    x.textAlign = "center"; x.textBaseline = "middle";
    NOTES.forEach(function (n, k) {
      var ink = inks[k];
      x.fillStyle = "rgb(" + Math.round(ink[0] * 255) + "," + Math.round(ink[1] * 255) + "," + Math.round(ink[2] * 255) + ")";
      x.font = "600 " + (n[0].length > 1 ? 66 : 78) + "px 'JetBrains Mono', ui-monospace, monospace";
      x.fillText(n[0], cell * k + cell / 2, cell / 2 + 3);
    });
    var tex = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, tex);
    gl.pixelStorei(gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL, false);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, c);
    gl.generateMipmap(gl.TEXTURE_2D);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR_MIPMAP_LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
    return tex;
  }

  function start(hero, canvas, still) {
    var gl = canvas.getContext("webgl2", { premultipliedAlpha: true, antialias: true, alpha: true });
    if (!gl) return false;
    var prog = gl.createProgram();
    gl.attachShader(prog, compile(gl, gl.VERTEX_SHADER, VS));
    gl.attachShader(prog, compile(gl, gl.FRAGMENT_SHADER, FS));
    gl.linkProgram(prog);
    if (!gl.getProgramParameter(prog, gl.LINK_STATUS)) return false;
    gl.useProgram(prog);
    var vao = gl.createVertexArray(); gl.bindVertexArray(vao);
    var quad = gl.createBuffer(); gl.bindBuffer(gl.ARRAY_BUFFER, quad);
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 1, -1, -1, 1, 1, 1]), gl.STATIC_DRAW);
    gl.enableVertexAttribArray(0); gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0);
    var inst = gl.createBuffer(); gl.bindBuffer(gl.ARRAY_BUFFER, inst);
    [1, 2, 3].forEach(function (loc, i) { gl.enableVertexAttribArray(loc); gl.vertexAttribPointer(loc, 4, gl.FLOAT, false, 48, i * 16); gl.vertexAttribDivisor(loc, 1); });
    gl.enable(gl.BLEND); gl.blendFunc(gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
    gl.activeTexture(gl.TEXTURE0); letterAtlas(gl, INK);
    gl.uniform1i(gl.getUniformLocation(prog, "letters"), 0);
    gl.uniform1f(gl.getUniformLocation(prog, "cells"), NOTES.length);
    var uView = gl.getUniformLocation(prog, "view");

    var W = 0, H = 0, L = null, flakes = [], lights = [], data = new Float32Array(48 / 4 * 600);
    function size() {
      var dpr = Math.min(window.devicePixelRatio || 1, W < 700 ? 1.75 : 2);
      W = hero.clientWidth; H = hero.clientHeight;
      canvas.width = Math.round(W * dpr); canvas.height = Math.round(H * dpr);
      canvas.style.width = W + "px"; canvas.style.height = H + "px";
      gl.viewport(0, 0, canvas.width, canvas.height);
      gl.uniform2f(uView, W, H);
      L = layout(W, H);
      var r = rng(29), n = L.phone ? 70 : 150;
      flakes = [];
      for (var i = 0; i < n; i++) {
        var z = r();   // 0 far … 1 near
        flakes.push({ x: r() * W, y: r() * H, z: z, s: 0.8 + z * z * (L.phone ? 2.4 : 3.2), v: 8 + z * 26, ph: r() * 6.28, sw: 6 + r() * 14 });
      }
      lights = [];
      for (var j = 0; j < (L.phone ? 5 : 9); j++) {
        var hue = [[0.61, 0.76, 1.0], [0.37, 0.77, 0.6], [0.95, 0.87, 0.71]][j % 3];
        lights.push({ x: r() * W, y: H * (0.15 + r() * 0.7), s: 18 + r() * 34, c: hue, a: 0.05 + r() * 0.07 });
      }
    }
    var k = 0;
    function push(x, y, hw, hh, rgb, a, mode, rot, letter, spin) {
      var o = k * 12; data[o] = x; data[o + 1] = y; data[o + 2] = hw; data[o + 3] = hh;
      data[o + 4] = rgb[0]; data[o + 5] = rgb[1]; data[o + 6] = rgb[2]; data[o + 7] = a;
      data[o + 8] = mode; data[o + 9] = rot || 0; data[o + 10] = letter || 0; data[o + 11] = spin || 0; k++;
    }
    function frame(t) {
      k = 0;
      lights.forEach(function (l) { push(l.x, l.y, l.s, l.s, l.c, l.a, 0, 0, 0.2); });
      flakes.forEach(function (f) { if (f.z < 0.55) push(f.x + Math.sin(t * 0.0006 + f.ph) * f.sw, f.y, f.s, f.s, [1, 1, 1], 0.25 + f.z * 0.5, 0, 0, 0.1 + f.z * 0.5); });
      L.baubles.forEach(function (b) {
        var ang = Math.sin(t * 0.0011 + b.k * 0.8) * 0.06;              // the swing, about the hook on the garland's top line
        var len = b.cy - b.hook, cx = b.x + Math.sin(ang) * len, cy = b.hook + Math.cos(ang) * len;
        var g = GLASS[b.k];
        push((b.x + cx) / 2, (b.hook + cy - b.r) / 2, 0.75, (cy - b.r - b.hook) / 2, [0.78, 0.84, 0.95], 0.55, 1, -ang);   // string
        push(cx, cy, b.r * 2.2, b.r * 2.2, g, 0.13, 0, 0, 0.0);                                                    // glow
        push(cx - Math.sin(ang) * b.r, cy - Math.cos(ang) * (b.r + 2), b.r * 0.34, b.r * 0.22, [1, 1, 1], 1, 2, -ang); // cap
        push(cx, cy, b.r, b.r, g, 1, 3, -ang, b.k, Math.sin(t * 0.0009 + b.k) * 0.12);                               // glass
      });
      flakes.forEach(function (f) { if (f.z >= 0.55) push(f.x + Math.sin(t * 0.0006 + f.ph) * f.sw, f.y, f.s, f.s, [1, 1, 1], 0.3 + f.z * 0.4, 0, 0, 0.35 + f.z * 0.4); });
      gl.clearColor(0, 0, 0, 0); gl.clear(gl.COLOR_BUFFER_BIT);
      gl.bindBuffer(gl.ARRAY_BUFFER, inst);
      gl.bufferData(gl.ARRAY_BUFFER, data.subarray(0, k * 12), gl.DYNAMIC_DRAW);
      gl.drawArraysInstanced(gl.TRIANGLE_STRIP, 0, 4, k);
    }
    var last = 0, running = false, seen = true;
    function tick(now) {
      if (!running) return;
      var dt = Math.min(now - (last || now), 50) / 1000; last = now;
      flakes.forEach(function (f) { f.y += f.v * dt; if (f.y > H + 8) { f.y = -8; } });
      frame(now);
      requestAnimationFrame(tick);
    }
    function go() { if (still || running || !seen || document.hidden) return; running = true; last = 0; requestAnimationFrame(tick); }
    function halt() { running = false; }
    size();
    frame(4000);
    if (!still) {
      if ("IntersectionObserver" in window) new IntersectionObserver(function (e) { seen = e[0].isIntersecting; if (seen) go(); else halt(); }).observe(hero);
      document.addEventListener("visibilitychange", function () { if (document.hidden) halt(); else go(); });
      go();
    }
    var rt; window.addEventListener("resize", function () { clearTimeout(rt); rt = setTimeout(function () { size(); frame(4000); }, 150); });
    return true;
  }

  
  function hex(c) { return "rgb(" + c.map(function (v) { return Math.round(v * 255); }).join(",") + ")"; }

  /** The still layer: the garland's lines, faint stars, the hills and pines; the baubles too when WebGL2 is not to be had. */
  function sky(svg, withBaubles) {
    var W = hero.clientWidth, H = hero.clientHeight, L = layout(W, H), out = [], r = rng(11);
    svg.setAttribute("viewBox", "0 0 " + W + " " + H);
    out.push("<defs>" + GLASS.map(function (g, k) {
      return '<radialGradient id="xg' + k + '" cx="35%" cy="30%" r="75%"><stop offset="0" stop-color="#fff"/><stop offset=".22" stop-color="' + hex(g) +
        '"/><stop offset="1" stop-color="' + hex(g.map(function (v) { return v * 0.35; })) + '"/></radialGradient>';
    }).join("") + "</defs>");
    for (var i = 0; i < (L.phone ? 40 : 90); i++) {
      out.push('<circle cx="' + (r() * W).toFixed(1) + '" cy="' + (r() * H * 0.9).toFixed(1) + '" r="' + (0.5 + r() * 0.9).toFixed(2) + '" fill="#e8efff" fill-opacity="' + (0.10 + r() * 0.3).toFixed(2) + '"/>');
    }
    for (var l = 0; l < 5; l++) {
      var d = "M-10 " + L.y(-10, l).toFixed(1);
      for (var x = 0; x <= W + 10; x += 20) d += " L" + x + " " + L.y(x, l).toFixed(1);
      out.push('<path d="' + d + '" fill="none" stroke="#9cb4e6" stroke-opacity="' + (l === 0 ? 0.5 : 0.22) + '" stroke-width="' + (l === 0 ? 1.6 : 1.2) + '"/>');
    }
    if (withBaubles) L.baubles.forEach(function (b) {
      out.push('<line x1="' + b.x + '" y1="' + b.hook + '" x2="' + b.x + '" y2="' + (b.cy - b.r) + '" stroke="#c9d6f0" stroke-opacity=".55"/>');
      out.push('<circle cx="' + b.x + '" cy="' + b.cy + '" r="' + b.r + '" fill="url(#xg' + b.k + ')"/>');
      out.push('<text x="' + b.x + '" y="' + (b.cy + b.r * 0.36) + '" text-anchor="middle" font-family="JetBrains Mono, monospace" font-weight="600" font-size="' + (b.r * 0.95) + '" fill="' + hex(INK[b.k]) + '">' + b.syl.replace("'", "&#39;") + "</text>");
    });
    var base = H;
    out.push('<path d="M0 ' + (base - 70) + " C " + W * 0.2 + " " + (base - 120) + " " + W * 0.42 + " " + (base - 40) + " " + W * 0.62 + " " + (base - 78) + " S " + W * 0.9 + " " + (base - 120) + " " + W + " " + (base - 84) + " V " + base + ' H0Z" fill="#dfe9ff" fill-opacity=".06"/>');
    out.push('<path d="M0 ' + (base - 36) + " C " + W * 0.25 + " " + (base - 70) + " " + W * 0.5 + " " + (base - 14) + " " + W * 0.75 + " " + (base - 44) + " S " + W * 0.95 + " " + (base - 58) + " " + W + " " + (base - 40) + " V " + base + ' H0Z" fill="#e8f0ff" fill-opacity=".10"/>');
    function tree(cx, foot, h) {
      var w = h * 0.55, s = "";
      for (var t = 0; t < 3; t++) {
        var ty = foot - h * (0.18 + t * 0.27), tw = w * (1 - t * 0.24);
        s += '<path d="M' + (cx - tw / 2) + " " + (ty + h * 0.22) + " L" + cx + " " + (ty - h * 0.24) + " L" + (cx + tw / 2) + " " + (ty + h * 0.22) + 'Z" fill="#123f30"/>';
        s += '<path d="M' + (cx - tw * 0.18) + " " + (ty - h * 0.12) + " L" + cx + " " + (ty - h * 0.24) + " L" + (cx + tw * 0.18) + " " + (ty - h * 0.12) + 'Z" fill="#e8f0ff" fill-opacity=".35"/>';
      }
      return s + '<rect x="' + (cx - h * 0.04) + '" y="' + (foot - h * 0.18) + '" width="' + h * 0.08 + '" height="' + h * 0.18 + '" fill="#0b291f"/>';
    }
    [[0.03, 120], [0.075, 84], [0.115, 60], [0.9, 70], [0.945, 112], [0.985, 80]].forEach(function (t) {
      if (L.phone && t[1] < 80) return;
      out.push(tree(W * t[0], base - 22, t[1] * (L.phone ? 0.7 : 1)));
    });
    svg.innerHTML = out.join("");
  }

  /** The hero's words, shorter for the season: what a first visit reads at a glance. */
  function words() {
    var h1 = document.getElementById("hero-title"), lead = hero.querySelector(".lead"), note = hero.querySelector(".try-note");
    if (h1) h1.innerHTML = 'Hum a carol.<br><span class="season-hero-l2">Get the solfa.</span>';
    if (lead) lead.textContent = "Any tune you sing, written out in Tonic Solfa and staff.";
    if (note) note.textContent = "Free, no account needed.";
    var carols = hero.querySelector('.season-line[data-season-show="christmas"] > span');
    if (carols) carols.innerHTML = "<strong>35 carols</strong> ready to sing";
  }

  /** The app's Christmas cap on the sample sheet's corner (the sheet season.js swaps in, whenever it lands). */
  function cap() {
    var f = hero.querySelector(".hero-sheet .sheet");
    if (!f || f.querySelector(".season-hero-cap")) return;
    var img = new Image();
    img.className = "season-hero-cap"; img.src = CAP; img.alt = ""; img.setAttribute("aria-hidden", "true");
    f.appendChild(img);
  }

  function dress() {
    document.documentElement.classList.add("season-hero");
    words();
    cap();
    document.documentElement.removeAttribute("data-season-wait");
    var col = hero.querySelector(".hero-sheet");
    if (col && "MutationObserver" in window) new MutationObserver(cap).observe(col, { childList: true });
    var scene = document.createElement("div");
    scene.className = "season-hero-scene"; scene.setAttribute("aria-hidden", "true");
    scene.innerHTML = '<svg></svg><canvas></canvas>';
    hero.insertBefore(scene, hero.firstChild);
    var svg = scene.firstChild, canvas = scene.lastChild, still = false, gl = false;
    try { still = window.matchMedia("(prefers-reduced-motion: reduce)").matches; } catch (e) { still = false; }
    function draw() {
      try { gl = start(hero, canvas, still); } catch (e) { gl = false; }
      if (!gl) canvas.remove(); else hero.classList.add("season-hero-3d");
      sky(svg, !gl);
      var rt;
      window.addEventListener("resize", function () { clearTimeout(rt); rt = setTimeout(function () { sky(svg, !gl); }, 150); });
    }
    // The syllables are drawn with the page's own mono face, so they wait for it (not long: it is the solfa's face too).
    var font = document.fonts && document.fonts.load ? document.fonts.load("600 64px 'JetBrains Mono'") : Promise.resolve();
    Promise.race([font, new Promise(function (r) { setTimeout(r, 1500); })]).then(draw, draw);
  }

  // Loaded early on a remembered Christmas (landing.js), so it waits for both its stylesheet and season.js's word.
  var styled = false, confirmed = !!(window.NfSeason && window.NfSeason.christmas), done = false;
  function both() { if (styled && confirmed && !done) { done = true; dress(); } }
  if (!confirmed) document.addEventListener("nf-season", function (e) { if (e.detail && e.detail.season === "christmas") { confirmed = true; both(); } });
  var link = document.createElement("link");
  link.rel = "stylesheet"; link.href = CSS;
  link.addEventListener("load", function () { styled = true; both(); });
  document.head.appendChild(link);
})();
