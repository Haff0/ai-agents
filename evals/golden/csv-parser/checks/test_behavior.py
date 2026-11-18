import unittest
import task

class Behavior(unittest.TestCase):
    def test_contract(self):
        self.assertEqual(task.parse_csv('a,"b,c",\r\n'), [['a', 'b,c', '']])
        self.assertEqual(task.parse_csv('"a\nb","c""d"\n'), [['a\nb', 'c"d']])
        self.assertEqual(task.parse_csv(''), [])
