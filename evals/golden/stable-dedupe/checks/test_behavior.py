import unittest
import task

class Behavior(unittest.TestCase):
    def test_contract(self):
        self.assertEqual(task.unique([3,1,3,2,1]),[3,1,2])
        self.assertEqual(task.unique(['z','a','z']),['z','a'])
        self.assertEqual(task.unique([]),[])
        source = __import__('inspect').getsource(task.unique)
        self.assertNotIn('sorted(',source)

