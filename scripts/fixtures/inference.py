"""Disposable Ollama transport fixture; never loaded by application deployments."""
import json
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer


class Handler(BaseHTTPRequestHandler):
    def do_POST(self):
        request = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
        if self.path not in ('/api/chat', '/api/generate'):
            self.send_error(404)
            return
        if request.get('prompt', '').rstrip().endswith('proxy-delay') or request.get('messages', [{}])[-1].get('content') == 'proxy-delay':
            time.sleep(65)
        body = json.dumps({
            'model': 'qwen3.5:4b', 'created_at': '2026-10-25T00:00:00Z',
            'message': {'role': 'assistant', 'content': 'proxy-fixture-response'},
            'response': 'proxy-fixture-response',
            'done': True, 'done_reason': 'stop',
        }).encode()
        self.send_response(200)
        self.send_header('Content-Type', 'application/json')
        self.send_header('Content-Length', str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *_):
        pass


ThreadingHTTPServer(('0.0.0.0', 11434), Handler).serve_forever()
