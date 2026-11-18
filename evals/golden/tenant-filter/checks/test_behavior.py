import unittest
import task

class Behavior(unittest.TestCase):
    def test_contract(self):
        rows=[{'tenant':'a','id':1},{'tenant':'b','id':2},{'id':3}]
        self.assertEqual(task.visible(rows,'a'),[rows[0]])
        self.assertEqual(task.visible(rows,None),[])
        self.assertEqual(task.visible(rows,''),[])
        self.assertEqual(len(rows),3)

