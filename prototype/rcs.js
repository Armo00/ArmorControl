/* RCS effects share the image's coordinate system and never control the game. */
(() => {
  window.ArmorRcs = { create(canvas, changed = () => {}) {
    const context = canvas.getContext('2d');
    let vesselId = null, image = null, packet = null, expiry = null, received = 0;
    function fresh() { return packet && performance.now() - received < 350 && !document.hidden; }
    function draw() {
      context.clearRect(0, 0, 768, 768);
      if (!fresh() || !image || image.vesselId !== vesselId || packet.imageRevision !== image.revision) return;
      for (const module of packet.rcs) for (const nozzle of module.nozzles || []) {
        if (!module.enabled || !nozzle.projected || !(nozzle.visualThrust > 0)
          || ![nozzle.x, nozzle.y, nozzle.dx, nozzle.dy, nozzle.strength].every(Number.isFinite)) continue;
        const x = nozzle.x * 768, y = nozzle.y * 768;
        const magnitude = Math.hypot(nozzle.dx, nozzle.dy);
        const strength = Math.sqrt(Math.max(0, Math.min(1, nozzle.strength)));
        const width = 1.4 + 2.6 * strength;
        context.save(); context.translate(x, y);
        if (magnitude < .02) {
          const glow = context.createRadialGradient(0, 0, 0, 0, 0, width * 1.6);
          glow.addColorStop(0, '#edfbff'); glow.addColorStop(1, 'rgba(139,214,255,0)');
          context.fillStyle = glow; context.beginPath(); context.arc(0, 0, width * 1.6, 0, Math.PI * 2); context.fill();
        } else {
          context.rotate(Math.atan2(nozzle.dy, nozzle.dx));
          const length = Math.max(width * 1.5, (12 + 30 * strength) * Math.min(1, magnitude));
          const plume = context.createLinearGradient(0, 0, length, 0);
          plume.addColorStop(0, 'rgba(236,251,255,.95)'); plume.addColorStop(.22, 'rgba(170,227,255,.8)');
          plume.addColorStop(1, 'rgba(100,186,243,0)');
          context.fillStyle = plume; context.beginPath(); context.moveTo(0, -.8);
          context.lineTo(length, -width); context.quadraticCurveTo(length * 1.15, 0, length, width);
          context.lineTo(0, .8); context.closePath(); context.fill();
          context.fillStyle = 'rgba(238,252,255,.9)'; context.beginPath(); context.moveTo(0, -.7);
          context.lineTo(length * .42, 0); context.lineTo(0, .7); context.fill();
        }
        context.restore();
      }
    }
    function clear() { clearTimeout(expiry); packet = null; image = null; draw(); changed(); }
    document.addEventListener('visibilitychange', () => { if (document.hidden) clear(); });
    return {
      reset(id) { vesselId = id || null; clear(); },
      clear,
      image(metadata) { image = metadata; draw(); },
      accept(value) {
        if (document.hidden || value.version !== 1 || !vesselId || value.vesselId !== vesselId || !Array.isArray(value.rcs)
          || !Number.isFinite(value.sequence) || !Number.isFinite(value.imageRevision)
          || (packet && value.sequence <= packet.sequence)) return;
        packet = value; received = performance.now(); clearTimeout(expiry);
        expiry = setTimeout(() => { packet = null; draw(); changed(); }, 350);
        draw(); changed();
      },
      module(partId, index) { return fresh() ? packet.rcs.find(m => Number(m.partId) === Number(partId) && Number(m.moduleIndex) === Number(index)) : null; }
    };
  } };
})();
