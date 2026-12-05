"""生成带测量脚本的临时页面副本，用 Edge --dump-dom 抓取真实布局尺寸。"""
import os
import re

WS = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SITE = os.path.join(WS, "site")
html = open(os.path.join(SITE, "index.html"), encoding="utf-8").read()

MEASURE = r"""
<script>
window.addEventListener('load', function () {
  setTimeout(function () {
    var out = [];
    function m(label, sel) {
      var el = typeof sel === 'string' ? document.querySelector(sel) : sel;
      if (!el) { out.push(label + ' = MISSING'); return; }
      var r = el.getBoundingClientRect();
      out.push(label + ' = x:' + Math.round(r.left) + ' y:' + Math.round(r.top)
        + ' w:' + Math.round(r.width) + ' h:' + Math.round(r.height));
    }
    m('DOC_H', document.documentElement);
    m('nav', '.nav');
    m('hero', '.hero');
    m('hero-copy', '.hero-copy');
    m('hero-h1', '.hero h1');
    m('hero-shot', '.hero-shot');
    m('fake-window', '.fake-window');
    m('cards', '.cards');
    m('card0', '.cards .card');
    m('gallery', '.gallery');
    m('gallery-dialog', '.gallery-dialog');
    m('steps', '.steps');
    m('dl-band', '.dl-band');
    m('faq', '.faq');
    m('oss-badges', '.oss-badges');
    m('foot', '.foot');

    // 每张截图的自然尺寸与显示尺寸，检查是否被裁
    var imgs = document.querySelectorAll('.shot img');
    for (var i = 0; i < imgs.length; i++) {
      var im = imgs[i];
      var r = im.getBoundingClientRect();
      out.push('shot' + i + ' = ' + im.naturalWidth + 'x' + im.naturalHeight
        + ' -> ' + Math.round(r.width) + 'x' + Math.round(r.height)
        + ' ratio=' + (r.width / r.height).toFixed(3)
        + ' nat=' + (im.naturalWidth / im.naturalHeight).toFixed(3));
    }

    // 是否出现横向滚动（溢出）
    out.push('SCROLL_W = ' + document.documentElement.scrollWidth
      + ' clientW=' + document.documentElement.clientWidth);
    out.push('REVEAL_IN = ' + document.querySelectorAll('.reveal.in').length
      + '/' + document.querySelectorAll('.reveal').length);

    var pre = document.createElement('pre');
    pre.id = 'MEASURE';
    pre.textContent = '\nMEASURE-BEGIN\n' + out.join('\n') + '\nMEASURE-END\n';
    document.body.appendChild(pre);
  }, 400);
});
</script>
"""

html2 = html.replace("</body>", MEASURE + "</body>")
open(os.path.join(SITE, "_measure.html"), "w", encoding="utf-8", newline="\n").write(html2)
print("wrote _measure.html", len(html2))