import unittest
import task

class DivisionTests(unittest.TestCase):
    def test_fraction(self):
        self.assertEqual(task.divide(3, 2), 1.5)
    def test_negative(self):
        self.assertEqual(task.divide(-4, 2), -2)
    def test_zero_denominator(self):
        with self.assertRaises(ValueError): task.divide(1, 0)
