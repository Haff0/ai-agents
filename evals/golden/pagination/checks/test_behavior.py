import unittest
import task

class Behavior(unittest.TestCase):
    def test_contract(self):
        self.assertEqual(task.page([1,2,3,4,5],1,2),[1,2])
        self.assertEqual(task.page([1,2,3,4,5],3,2),[5])
        self.assertEqual(task.page([1],8,2),[])
        for n,s in [(0,1),(1,0),(-1,2)]:
            with self.assertRaises(ValueError): task.page([1],n,s)

