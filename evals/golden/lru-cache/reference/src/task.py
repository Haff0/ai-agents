from collections import OrderedDict

class Lru:
    def __init__(self, capacity):
        if capacity < 1: raise ValueError('capacity')
        self.capacity, self.values = capacity, OrderedDict()
    def put(self, key, value):
        self.values[key] = value
        self.values.move_to_end(key)
        if len(self.values) > self.capacity: self.values.popitem(last=False)
    def get(self, key):
        if key not in self.values: return None
        self.values.move_to_end(key)
        return self.values[key]
