// Item 19: WebGL Highlight Clip Exporter via HTMLCanvasElement.captureStream + MediaRecorder.
mergeInto(LibraryManager.library, {
  PoClip_ToggleRecord: function (filenamePtr) {
    var canvas = document.getElementById("unity-canvas") || document.querySelector("canvas");
    if (!canvas || typeof canvas.captureStream !== "function" || typeof MediaRecorder === "undefined") {
      return 0;
    }

    if (window.__poRecorder && window.__poRecorder.state === "recording") {
      window.__poRecorder.stop();
      return 2; // stopped and downloading
    }

    var filename = UTF8ToString(filenamePtr) || "posoccer_highlight.webm";
    var stream = canvas.captureStream(30);
    var chunks = [];
    var mime = MediaRecorder.isTypeSupported("video/webm;codecs=vp9")
      ? "video/webm;codecs=vp9"
      : "video/webm";

    var rec = new MediaRecorder(stream, { mimeType: mime });
    rec.ondataavailable = function (ev) {
      if (ev.data && ev.data.size > 0) chunks.push(ev.data);
    };
    rec.onstop = function () {
      var blob = new Blob(chunks, { type: "video/webm" });
      var url = URL.createObjectURL(blob);
      var a = document.createElement("a");
      a.href = url;
      a.download = filename;
      document.body.appendChild(a);
      a.click();
      setTimeout(function () {
        URL.revokeObjectURL(url);
        a.remove();
      }, 1500);
      window.__poRecorder = null;
    };
    rec.start();
    window.__poRecorder = rec;
    return 1; // started recording
  }
});
