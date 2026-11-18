import unittest
import task

class Behavior(unittest.TestCase):
    def test_contract(self):
        values=[' Bob ','','bob','ALICE',' Alice ','   ']
        self.assertEqual(task.normalize(values),['Bob','ALICE'])
        self.assertEqual(values[0],' Bob ')
        self.assertEqual(task.normalize([]),[])

