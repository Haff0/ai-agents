import unittest
import task

class Behavior(unittest.TestCase):
    def test_contract(self):
        self.assertTrue(task.safe('src/file.cs'))
        for p in ['', '/a', '../a','a/../b','a//b','a/.git/config','a/.GIT/x','C:/x','a\\b']:
            self.assertFalse(task.safe(p),p)

