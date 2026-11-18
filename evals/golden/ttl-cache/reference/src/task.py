class Cache:
    def __init__(self, clock):
        self.clock, self.values = clock, {}
    def put(self, key, value, ttl):
        if ttl < 0: raise ValueError('negative TTL')
        self.values[key] = (value, self.clock() + ttl)
    def get(self, key):
        if key not in self.values: return None
        value, expires = self.values[key]
        if self.clock() >= expires:
            del self.values[key]
            return None
        return value
