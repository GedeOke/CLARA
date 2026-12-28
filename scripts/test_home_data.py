import unittest
from home_data import check_split, match


class DatasetTests(unittest.TestCase):
    def test_candidate_requires_improvement_without_regressions(self):
        from home_data import improves

        current = [[1, 0, 0], [0, 0, 0], [30, 1, 1], [14, 2, 4], [13, 0, 7]]
        better = current[:3] + [[17, 0, 1], [19, 0, 1]]
        self.assertTrue(improves(current, better))
        self.assertFalse(improves(current, current))
        self.assertFalse(improves(current, [current[0], [0, 1, 0], *better[2:]]))
        self.assertFalse(improves(current, better[:4] + [[12, 0, 8]]))

    def test_pending_capture_rejected(self):
        with self.assertRaises(ValueError):
            check_split([dict(split="train", group="live", sha256="a", status="pending")])

    def test_verbose_errors_include_duplicate_detections(self):
        from home_data import unmatched
        box = [1, 50, 50, 20, 20]
        duplicate = [1, 51, 51, 20, 20]
        self.assertEqual(unmatched([box], [box, duplicate]), ([duplicate], []))

    def test_similar_frames_across_splits(self):
        import numpy as np
        from pack_home import check_views

        first = dict(split="train", file="first.png")
        other = dict(split="val", file="second.png")
        with self.assertRaises(ValueError):
            check_views([(first, np.zeros(3)), (other, np.ones(3))])
        check_views([(first, np.zeros(3)), (other, np.ones(3) * 40)])

    def test_leaks(self):
        a = dict(split="train", group="raid", sha256="a", status="approved")
        for b in (
            dict(split="test", group="raid", sha256="b", status="approved"),
            dict(split="val", group="copy", sha256="a", status="approved"),
        ):
            with self.assertRaises(ValueError):
                check_split([a, b])

    def test_duplicates_and_misses(self):
        self.assertEqual(
            match([[1, 50, 50, 20, 20]], [[1, 50, 50, 20, 20], [1, 51, 51, 20, 20]]),
            (1, 1, 0),
        )
        self.assertEqual(match([[1, 50, 50, 20, 20]], [[1, 70, 70, 20, 20]]), (0, 1, 1))
        self.assertEqual(match([], [[1, 70, 70, 20, 20]]), (0, 1, 0))

    def test_crop_patch_handles_border_boxes(self):
        import numpy as np
        from home_data import crop_patch

        frame = np.full((720, 1280, 3), 200, dtype=np.uint8)
        for (x, y) in [(14, 14), (1266, 706), (0, 0), (1279, 719)]:
            for radius, extent in [(26, 23), (34, 31)]:
                patch = crop_patch(frame, x, y, radius, extent)
                self.assertEqual(patch.shape, (2 * extent + 1, 2 * extent + 1, 3))
                self.assertEqual(patch.dtype, np.uint8)


if __name__ == "__main__":
    unittest.main()
