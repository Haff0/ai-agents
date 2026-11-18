import unittest
import task

class Behavior(unittest.TestCase):
    def test_contract(self):
        self.assertEqual(task.order({'a':['b'],'b':[],'c':[]}),['b','a','c'])
        self.assertEqual(task.order({}),[])
        for deps in [{'a':['a']},{'a':['b'],'b':['a']},{'a':['missing']}]:
            with self.assertRaises(ValueError): task.order(deps)

