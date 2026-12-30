// Realtime Database streaming for WebGL builds (used by DatabaseStream.cs).
// Opens an EventSource on a REST URL and queues the server's events; C# drains the queue
// once a frame with FirebaseStream_Poll. Polling from C# keeps this free of callbacks into
// managed code. See https://firebase.google.com/docs/reference/rest/database#section-streaming
var FirebaseStreamLib = {
  $FirebaseStreams: { nextId: 1, entries: {} },

  FirebaseStream_Open__deps: ['$FirebaseStreams'],
  FirebaseStream_Open: function (urlPtr) {
    var url = UTF8ToString(urlPtr);
    var id = FirebaseStreams.nextId++;
    var entry = { queue: [], source: null };
    FirebaseStreams.entries[id] = entry;

    var enqueue = function (type) {
      return function (event) {
        entry.queue.push({ e: type, d: event && event.data !== undefined ? event.data : null });
      };
    };

    try {
      var source = new EventSource(url);
      entry.source = source;
      source.addEventListener('put', enqueue('put'));
      source.addEventListener('patch', enqueue('patch'));
      source.addEventListener('cancel', enqueue('cancel'));
      source.addEventListener('auth_revoked', enqueue('auth_revoked'));
      source.onopen = enqueue('open');
      source.onerror = function () {
        // CLOSED (2) means the browser gave up; otherwise it is retrying by itself.
        entry.queue.push({ e: source.readyState === 2 ? 'closed' : 'error', d: null });
      };
    } catch (err) {
      entry.queue.push({ e: 'closed', d: String(err) });
    }
    return id;
  },

  FirebaseStream_Poll__deps: ['$FirebaseStreams'],
  FirebaseStream_Poll: function (id) {
    var entry = FirebaseStreams.entries[id];
    if (!entry || entry.queue.length === 0) {
      return 0;
    }
    var json = JSON.stringify(entry.queue);
    entry.queue = [];
    var size = lengthBytesUTF8(json) + 1;
    var buffer = _malloc(size);
    stringToUTF8(json, buffer, size);
    return buffer;
  },

  FirebaseStream_Close__deps: ['$FirebaseStreams'],
  FirebaseStream_Close: function (id) {
    var entry = FirebaseStreams.entries[id];
    if (entry) {
      if (entry.source) {
        entry.source.close();
      }
      delete FirebaseStreams.entries[id];
    }
  }
};

autoAddDeps(FirebaseStreamLib, '$FirebaseStreams');
mergeInto(LibraryManager.library, FirebaseStreamLib);
