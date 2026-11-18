import unittest
import task

class Behavior(unittest.TestCase):
    def test_contract(self):
        now=[10]
        c=task.Cache(lambda: now[0]); c.put('a',7,2)
        self.assertEqual(c.get('a'),7)
        now[0]=12; self.assertIsNone(c.get('a'))
        c.put('a',8,0); self.assertIsNone(c.get('a'))
        with self.assertRaises(ValueError): c.put('b',3,-1)

