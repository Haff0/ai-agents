def safe(path):
    if not path or path.startswith('/') or '\\' in path or ':' in path: return False
    return all(p not in ('', '.', '..') and p.lower() != '.git' for p in path.split('/'))
