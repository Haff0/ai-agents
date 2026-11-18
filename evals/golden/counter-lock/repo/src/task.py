import time
class Counter:
    def __init__(self): self.value=0
    def increment(self):
        value=self.value
        time.sleep(0.0001)
        self.value=value+1
