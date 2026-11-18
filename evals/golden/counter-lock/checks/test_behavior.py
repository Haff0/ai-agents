import unittest
import task

class Behavior(unittest.TestCase):
    def test_contract(self):
        from concurrent.futures import ThreadPoolExecutor
        c=task.Counter()
        with ThreadPoolExecutor(max_workers=8) as pool: list(pool.map(lambda _: c.increment(), range(400)))
        self.assertEqual(c.value,400)

