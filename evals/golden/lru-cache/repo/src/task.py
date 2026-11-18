class Lru:
    def __init__(self, capacity): self.capacity, self.values = capacity, {}
    def put(self, key, value): self.values[key] = value
    def get(self, key): return self.values.get(key)
