from urllib.parse import urlsplit

def route(method, path):
    if urlsplit(path).path != '/health':
        return 404, {'error': 'not found'}
    if method != 'GET':
        return 405, {'error': 'method not allowed'}
    return 200, {'status': 'ok'}
