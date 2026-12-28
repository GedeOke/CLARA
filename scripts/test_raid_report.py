import unittest
from raid_report import summarize


class RaidReportTests(unittest.TestCase):
    def test_rates_weight_time_and_exclude_incomplete_raids(self):
        rows = [
            dict(raid=i, session="live", strategy="NW", seconds=seconds,
                 partial=i == 3, loot=dict(Gold=g, Elixir=100, DarkElixir=5))
            for i, (seconds, g) in enumerate([(10, 200), (50, 800), (50, 0)], 1)
        ]
        summary = summarize(rows)
        self.assertEqual(summary["NW"]["combined_per_hour"], 72000)
        self.assertEqual(summary["NW"]["partial"], 1)
        self.assertEqual(summary["NW"]["dark"], 10)
        self.assertEqual(summary["all"]["raids"], 3)
        self.assertIsNone(summarize(rows[2:])["NW"]["combined_per_hour"])
        with self.assertRaises(ValueError):
            summarize(rows + rows)


if __name__ == "__main__":
    unittest.main()
