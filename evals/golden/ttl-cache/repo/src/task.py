class Cache:
    def __init__(self, clock): self.clock, self.values = clock, {}
    def put(self, key, value, ttl): self.values[key] = value
    def get(self, key): return self.values.get(key)
