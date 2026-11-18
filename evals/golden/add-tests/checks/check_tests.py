import importlib.util
import io
import unittest
import task

spec = importlib.util.spec_from_file_location('candidate_tests', 'tests/test_task.py')
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)
def run():
    suite = unittest.defaultTestLoader.loadTestsFromModule(module)
    assert suite.countTestCases() >= 3, 'need at least three test cases'
    return unittest.TextTestRunner(stream=io.StringIO()).run(suite).wasSuccessful()
assert run(), 'tests must pass for the correct implementation'
def wrong_exception(a, b):
    if b == 0: raise ZeroDivisionError()
    return a / b
for mutant in [lambda a,b: a // b, lambda a,b: abs(a / b), wrong_exception]:
    task.divide = mutant
    assert not run(), 'tests failed to detect a mutant'
