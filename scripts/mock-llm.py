#!/usr/bin/env python3
"""
A fake OpenAI-compatible model server for testing the API without a real model.

    python3 scripts/mock-llm.py [port]          (default 8099)

Then run the API with:
    Model__Provider=openai Model__BaseUrl=http://localhost:8099/v1 dotnet run --project src/ChatPersona.Api

Behaviour:
  - Replies "haha pagal 😂" / "tu bata" (streamed word by word when asked to stream).
  - If the user's message contains "breakchar", the first answer is "As an AI..." to test the
    out-of-character retry; the retry (whose prompt carries the stricter note) is in character.
  - Saves the last request body to /tmp/mock-llm-last.json so tests can inspect the prompt.
"""
import json
import sys
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

PORT = int(sys.argv[1]) if len(sys.argv) > 1 else 8099
NORMAL = "haha pagal 😂\ntu bata"
BROKEN = "As an AI language model, I don't have plans."


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_GET(self):
        if self.path.rstrip("/") == "/v1/models":
            self._json({"data": [{"id": "mock"}]})
        else:
            self.send_error(404)

    def do_POST(self):
        if self.path.rstrip("/") != "/v1/chat/completions":
            self.send_error(404)
            return
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        with open("/tmp/mock-llm-last.json", "w", encoding="utf-8") as f:
            json.dump(body, f, ensure_ascii=False, indent=1)

        messages = body["messages"]
        last_user = next(m["content"] for m in reversed(messages) if m["role"] == "user")
        stricter = "Never mention being an AI" in messages[0]["content"]
        answer = BROKEN if ("breakchar" in last_user and not stricter) else NORMAL

        if body.get("stream"):
            self.send_response(200)
            self.send_header("Content-Type", "text/event-stream")
            self.end_headers()
            for word in answer.replace("\n", " \n ").split(" "):
                piece = word if word == "\n" else word + " "
                chunk = {"choices": [{"index": 0, "delta": {"content": piece}}]}
                self.wfile.write(f"data: {json.dumps(chunk, ensure_ascii=False)}\n\n".encode())
                self.wfile.flush()
                time.sleep(0.01)
            self.wfile.write(b"data: [DONE]\n\n")
        else:
            self._json({"choices": [{"index": 0, "message": {"role": "assistant", "content": answer}}]})

    def _json(self, obj):
        data = json.dumps(obj, ensure_ascii=False).encode()
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)


if __name__ == "__main__":
    print(f"mock model on http://localhost:{PORT}/v1", flush=True)
    ThreadingHTTPServer(("127.0.0.1", PORT), Handler).serve_forever()
