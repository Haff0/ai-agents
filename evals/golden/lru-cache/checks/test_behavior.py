import unittest
import task

class Behavior(unittest.TestCase):
    def test_contract(self):
        c=task.Lru(2); c.put('a',1); c.put('b',2)
        self.assertEqual(c.get('a'),1); c.put('c',3)
        self.assertIsNone(c.get('b')); self.assertEqual(c.get('c'),3)
        c.put('a',9); c.put('d',4); self.assertIsNone(c.get('c'))
        with self.assertRaises(ValueError): task.Lru(0)

