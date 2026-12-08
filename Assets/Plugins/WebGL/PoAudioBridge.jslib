// Item 12, 13, 18, 19, 20: WebGL Web Audio API Procedural Modal Synth, Stadium Convolution Reverb,
// Granular Turf Bed, Bio-Acoustic Animal Vocalizer, Ball Aerodynamics & Web Speech Bridge.
mergeInto(LibraryManager.library, {
  PoAudio_Init: function () {
    if (window.__poAudio) return 1;
    var AudioCtx = window.AudioContext || window.webkitAudioContext;
    if (!AudioCtx) return 0;

    var ctx = new AudioCtx();
    var master = ctx.createGain();
    master.gain.value = 0.75;
    master.connect(ctx.destination);

    // Synthesize stereo stadium impulse response for ConvolverNode.
    var irLen = Math.floor(ctx.sampleRate * 0.85);
    var ir = ctx.createBuffer(2, irLen, ctx.sampleRate);
    for (var ch = 0; ch < 2; ch++) {
      var d = ir.getChannelData(ch);
      for (var i = 0; i < irLen; i++) {
        var decay = Math.pow(1 - i / irLen, 3.2);
        d[i] = (Math.random() * 2 - 1) * decay * 0.35;
      }
    }
    var reverb = ctx.createConvolver();
    reverb.buffer = ir;
    var wet = ctx.createGain();
    wet.gain.value = 0.22;
    reverb.connect(wet);
    wet.connect(master);

    // Shared white noise buffer for granular turf and ball aerodynamics.
    var noiseBuf = ctx.createBuffer(1, ctx.sampleRate * 2, ctx.sampleRate);
    var nd = noiseBuf.getChannelData(0);
    for (var n = 0; n < nd.length; n++) nd[n] = Math.random() * 2 - 1;

    // 1. Granular turf-friction noise bed
    var noiseSrc = ctx.createBufferSource();
    noiseSrc.buffer = noiseBuf;
    noiseSrc.loop = true;
    var noiseFilter = ctx.createBiquadFilter();
    noiseFilter.type = "bandpass";
    noiseFilter.frequency.value = 950;
    noiseFilter.Q.value = 1.4;
    var noiseGain = ctx.createGain();
    noiseGain.gain.value = 0.0;
    noiseSrc.connect(noiseFilter);
    noiseFilter.connect(noiseGain);
    noiseGain.connect(master);
    noiseSrc.start();

    // 2. Continuous ball aerodynamics & Magnus-spin swish node (Item 19)
    var aeroSrc = ctx.createBufferSource();
    aeroSrc.buffer = noiseBuf;
    aeroSrc.loop = true;
    var aeroFilter = ctx.createBiquadFilter();
    aeroFilter.type = "bandpass";
    aeroFilter.frequency.value = 600;
    aeroFilter.Q.value = 3.2;
    var aeroGain = ctx.createGain();
    aeroGain.gain.value = 0.0;
    var aeroPan = ctx.createStereoPanner ? ctx.createStereoPanner() : null;
    aeroSrc.connect(aeroFilter);
    aeroFilter.connect(aeroGain);
    if (aeroPan) {
      aeroGain.connect(aeroPan);
      aeroPan.connect(master);
    } else {
      aeroGain.connect(master);
    }
    aeroSrc.start();

    window.__poAudio = {
      ctx: ctx,
      master: master,
      reverb: reverb,
      wet: wet,
      noiseFilter: noiseFilter,
      noiseGain: noiseGain,
      aeroFilter: aeroFilter,
      aeroGain: aeroGain,
      aeroPan: aeroPan,
      muted: false
    };
    return 1;
  },

  PoAudio_PlayModalStrike: function (surfaceId, loudness, pan, pitchScale) {
    var a = window.__poAudio;
    if (!a || a.muted || loudness <= 0.01) return;
    if (a.ctx.state === "suspended") a.ctx.resume();

    var now = a.ctx.currentTime;
    var tables = [
      [118, 285, 510],
      [195, 420, 890],
      [620, 1280, 2140],
      [92, 180, 340],
      [420, 980, 1850],
      [140, 310, 650]
    ];
    var modes = tables[surfaceId % tables.length];
    var decay = surfaceId === 2 ? 0.34 : surfaceId === 4 ? 0.14 : 0.11;

    var panner = a.ctx.createStereoPanner ? a.ctx.createStereoPanner() : null;
    var bus = a.ctx.createGain();
    bus.gain.setValueAtTime(Math.min(0.65, loudness * 0.45), now);
    bus.gain.exponentialRampToValueAtTime(0.0008, now + decay);

    if (panner) {
      panner.pan.value = Math.max(-1, Math.min(1, pan));
      bus.connect(panner);
      panner.connect(a.master);
      panner.connect(a.reverb);
    } else {
      bus.connect(a.master);
      bus.connect(a.reverb);
    }

    for (var i = 0; i < modes.length; i++) {
      var osc = a.ctx.createOscillator();
      var g = a.ctx.createGain();
      osc.type = i === 0 ? "triangle" : "sine";
      osc.frequency.setValueAtTime(modes[i] * Math.max(0.6, Math.min(1.6, pitchScale)), now);
      g.gain.value = i === 0 ? 0.55 : i === 1 ? 0.30 : 0.15;
      osc.connect(g);
      g.connect(bus);
      osc.start(now);
      osc.stop(now + decay + 0.02);
    }
  },

  // Item 18: WebGL Bio-Acoustic Animal Vocalizer (8 species archetypes)
  PoAudio_PlayAnimalCall: function (speciesId, moodId, intensity, pan, pitchBias) {
    var a = window.__poAudio;
    if (!a || a.muted || intensity <= 0.02) return 0;
    if (a.ctx.state === "suspended") a.ctx.resume();

    var now = a.ctx.currentTime;
    var p = Math.max(0.7, Math.min(1.4, pitchBias));
    // Species base/end Hz and duration: 0=Wolf, 1=Lion, 2=Hawk, 3=Panther, 4=Bear, 5=Bull, 6=Hyena, 7=Gorilla
    var startHz = [320, 145, 2550, 195, 110, 135, 440, 185][speciesId % 8] * p;
    var endHz =   [480,  82, 1350, 125,  68,  95, 860, 330][speciesId % 8] * p;
    var dur =     [0.65, 0.65, 0.42, 0.44, 0.52, 0.36, 0.55, 0.56][speciesId % 8];

    var osc = a.ctx.createOscillator();
    var mod = a.ctx.createOscillator();
    var modGain = a.ctx.createGain();
    var filter = a.ctx.createBiquadFilter();
    var env = a.ctx.createGain();

    osc.type = (speciesId === 1 || speciesId === 4 || speciesId === 5) ? "sawtooth" : "triangle";
    osc.frequency.setValueAtTime(startHz, now);
    osc.frequency.exponentialRampToValueAtTime(Math.max(45, endHz), now + dur);

    // Vocal-fold growl / syrinx FM modulation
    mod.frequency.value = speciesId === 2 ? 62 : (speciesId === 1 || speciesId === 3) ? 30 : 12;
    modGain.gain.value = speciesId === 2 ? 180 : 28;
    mod.connect(modGain);
    modGain.connect(osc.frequency);

    filter.type = "bandpass";
    filter.frequency.value = speciesId === 2 ? 1900 : (speciesId === 0 || speciesId === 6) ? 780 : 360;
    filter.Q.value = 1.8;

    env.gain.setValueAtTime(0.001, now);
    env.gain.linearRampToValueAtTime(Math.min(0.42, 0.16 + intensity * 0.24), now + 0.05);
    env.gain.exponentialRampToValueAtTime(0.001, now + dur);

    osc.connect(filter);
    filter.connect(env);
    if (a.ctx.createStereoPanner) {
      var sp = a.ctx.createStereoPanner();
      sp.pan.value = Math.max(-1, Math.min(1, pan));
      env.connect(sp);
      sp.connect(a.master);
      sp.connect(a.reverb);
    } else {
      env.connect(a.master);
      env.connect(a.reverb);
    }

    osc.start(now);
    mod.start(now);
    osc.stop(now + dur + 0.03);
    mod.stop(now + dur + 0.03);
    return 1;
  },

  PoAudio_UpdateGranular: function (excitation, timeStretch, weatherMode, muted) {
    var a = window.__poAudio;
    if (!a) return;
    a.muted = !!muted;
    if (a.muted) {
      a.noiseGain.gain.setTargetAtTime(0, a.ctx.currentTime, 0.04);
      return;
    }
    var freqs = [850, 1650, 460, 2400];
    var f = freqs[weatherMode % freqs.length] * Math.max(0.4, Math.min(1.4, timeStretch));
    a.noiseFilter.frequency.setTargetAtTime(f, a.ctx.currentTime, 0.06);
    a.noiseGain.gain.setTargetAtTime(Math.max(0, Math.min(0.16, excitation * 0.12)), a.ctx.currentTime, 0.06);
  },

  PoAudio_UpdateBallAero: function (speedNorm, spinNorm, pan, muted) {
    var a = window.__poAudio;
    if (!a) return;
    if (muted || speedNorm < 0.15) {
      a.aeroGain.gain.setTargetAtTime(0, a.ctx.currentTime, 0.05);
      return;
    }
    var freq = 380 + speedNorm * 1100 + spinNorm * 750;
    a.aeroFilter.frequency.setTargetAtTime(freq, a.ctx.currentTime, 0.04);
    a.aeroGain.gain.setTargetAtTime(Math.min(0.15, speedNorm * 0.09 + spinNorm * 0.06), a.ctx.currentTime, 0.04);
    if (a.aeroPan) a.aeroPan.pan.setTargetAtTime(Math.max(-1, Math.min(1, pan)), a.ctx.currentTime, 0.04);
  },

  PoAudio_SetAcousticProfile: function (wetMix) {
    var a = window.__poAudio;
    if (!a) return;
    a.wet.gain.setTargetAtTime(Math.max(0, Math.min(0.6, wetMix)), a.ctx.currentTime, 0.1);
  },

  PoAudio_SpeakAnnouncement: function (textPtr, rate, pitch) {
    if (typeof window === "undefined" || !("speechSynthesis" in window)) return 0;
    var text = UTF8ToString(textPtr);
    if (!text) return 0;
    try {
      window.speechSynthesis.cancel();
      var u = new SpeechSynthesisUtterance(text);
      u.rate = Math.max(0.7, Math.min(1.4, rate));
      u.pitch = Math.max(0.6, Math.min(1.5, pitch));
      u.volume = 0.85;
      window.speechSynthesis.speak(u);
      return 1;
    } catch (e) {
      return 0;
    }
  }
});
