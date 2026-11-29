"""Re-export wrapper so both `scripts/tests` (CI) and `scripts/` discovery run the suite."""

import unittest

from tests.test_project_workflow_qualification import QualifyProjectWorkflowTests

__all__ = ["QualifyProjectWorkflowTests"]

if __name__ == "__main__":
    unittest.main()
