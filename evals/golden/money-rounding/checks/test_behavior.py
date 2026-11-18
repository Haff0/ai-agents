import unittest
import task

class Behavior(unittest.TestCase):
    def test_contract(self):
        self.assertEqual(task.total(['1.005']),'1.01')
        self.assertEqual(task.total(['0.1','0.2']),'0.30')
        self.assertEqual(task.total([]),'0.00')
        with self.assertRaises(ValueError): task.total(['-1'])

