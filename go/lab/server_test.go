package lab

// The lab's fixture server (lab/server.mjs), in Go so the test binary
// owns it: static files from lab/fixtures, the dynamic routes the
// network cases need, and a WebSocket echo. It listens on 127.0.0.1;
// localhost on the same port is a second origin of it.

import (
	"bufio"
	"crypto/sha1"
	"encoding/base64"
	"encoding/binary"
	"encoding/json"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"time"
)

var origin string

func startServer() func() {
	srv := httptest.NewServer(http.HandlerFunc(serve))
	origin = srv.URL
	return srv.Close
}

func fixtures() string { return filepath.Join("..", "..", "lab", "fixtures") }

func respond(w http.ResponseWriter, status int, headers map[string]string, body []byte) {
	for k, v := range headers {
		w.Header().Set(k, v)
	}
	w.WriteHeader(status)
	_, _ = w.Write(body)
}

func respondJSON(w http.ResponseWriter, v any) {
	b, _ := json.Marshal(v)
	respond(w, 200, map[string]string{"content-type": "application/json", "access-control-allow-origin": "*"}, b)
}

func contentType(path string) string {
	switch strings.TrimPrefix(filepath.Ext(path), ".") {
	case "html":
		return "text/html; charset=utf-8"
	case "js":
		return "text/javascript"
	case "css":
		return "text/css"
	case "json":
		return "application/json"
	case "png":
		return "image/png"
	case "svg":
		return "image/svg+xml"
	case "txt":
		return "text/plain"
	}
	return "application/octet-stream"
}

func serve(w http.ResponseWriter, r *http.Request) {
	if strings.EqualFold(r.Header.Get("upgrade"), "websocket") {
		websocket(w, r)
		return
	}
	_, _ = io.Copy(io.Discard, r.Body)
	path := r.URL.Path
	switch path {
	case "/api/items":
		respondJSON(w, map[string]any{"items": []string{"alpha", "bravo", "charlie"}})
		return
	case "/api/echo-headers":
		m := map[string]string{"host": r.Host}
		for k, v := range r.Header {
			m[strings.ToLower(k)] = v[len(v)-1]
		}
		respondJSON(w, m)
		return
	case "/api/slow":
		time.Sleep(800 * time.Millisecond)
		respondJSON(w, map[string]any{"slow": true})
		return
	case "/redirect":
		respond(w, 302, map[string]string{"location": "/redirect-2"}, nil)
		return
	case "/redirect-2":
		respond(w, 301, map[string]string{"location": "/network/landed.html"}, nil)
		return
	case "/set-cookie":
		respond(w, 200, map[string]string{"set-cookie": "lab=1; Path=/", "content-type": "text/plain"}, []byte("ok"))
		return
	case "/cookies":
		respondJSON(w, map[string]any{"cookie": r.Header.Get("cookie")})
		return
	case "/download-file":
		respond(w, 200, map[string]string{"content-type": "text/plain", "content-disposition": `attachment; filename="report.txt"`}, []byte("lab report"))
		return
	case "/basic-auth":
		want := "Basic " + base64.StdEncoding.EncodeToString([]byte("lab:secret"))
		if r.Header.Get("authorization") != want {
			respond(w, 401, map[string]string{"www-authenticate": `Basic realm="lab"`, "content-type": "text/plain"}, []byte("no"))
			return
		}
		respond(w, 200, map[string]string{"content-type": "text/html"}, []byte(`<!doctype html><title>auth</title><p id="who">signed in</p>`))
		return
	}
	rel := strings.TrimPrefix(path, "/")
	for _, p := range strings.Split(rel, "/") {
		if p == ".." {
			respond(w, 403, nil, nil)
			return
		}
	}
	file := filepath.Join(fixtures(), filepath.FromSlash(rel))
	if st, err := os.Stat(file); err == nil && st.IsDir() {
		file = filepath.Join(file, "index.html")
	}
	body, err := os.ReadFile(file)
	if err != nil {
		respond(w, 404, map[string]string{"content-type": "text/plain"}, []byte("not found"))
		return
	}
	respond(w, 200, map[string]string{"content-type": contentType(file)}, body)
}

// websocket is a minimal WebSocket echo server (RFC 6455): text frames
// come back as echo:<text>.
func websocket(w http.ResponseWriter, r *http.Request) {
	h, ok := w.(http.Hijacker)
	if !ok {
		http.Error(w, "no hijack", 500)
		return
	}
	conn, rw, err := h.Hijack()
	if err != nil {
		return
	}
	defer conn.Close()
	sum := sha1.Sum([]byte(r.Header.Get("sec-websocket-key") + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"))
	accept := base64.StdEncoding.EncodeToString(sum[:])
	_, _ = conn.Write([]byte("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n"))
	echo(conn, rw.Reader)
}

func echo(conn net.Conn, reader *bufio.Reader) {
	send := func(op byte, data []byte) error {
		frame := []byte{0x80 | op}
		if len(data) < 126 {
			frame = append(frame, byte(len(data)))
		} else {
			frame = append(frame, 126, 0, 0)
			binary.BigEndian.PutUint16(frame[2:], uint16(len(data)))
		}
		_, err := conn.Write(append(frame, data...))
		return err
	}
	for {
		head := make([]byte, 2)
		if _, err := io.ReadFull(reader, head); err != nil {
			return
		}
		op := head[0] & 15
		n := int(head[1] & 127)
		if n == 126 {
			ext := make([]byte, 2)
			if _, err := io.ReadFull(reader, ext); err != nil {
				return
			}
			n = int(binary.BigEndian.Uint16(ext))
		}
		mask := make([]byte, 4)
		if _, err := io.ReadFull(reader, mask); err != nil {
			return
		}
		data := make([]byte, n)
		if _, err := io.ReadFull(reader, data); err != nil {
			return
		}
		for i := range data {
			data[i] ^= mask[i%4]
		}
		switch op {
		case 8:
			_ = send(8, data[:min(len(data), 2)])
			return
		case 1:
			if send(1, append([]byte("echo:"), data...)) != nil {
				return
			}
		}
	}
}
