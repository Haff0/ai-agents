import unittest
import task

class Behavior(unittest.TestCase):
    def test_contract(self):
        self.assertEqual(task.route('GET','/health'),(200,{'status':'ok'}))
        self.assertEqual(task.route('GET','/health?q=x')[0],200)
        self.assertEqual(task.route('POST','/health')[0],405)
        self.assertEqual(task.route('GET','/other')[0],404)

