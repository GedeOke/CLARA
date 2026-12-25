import unittest
from home_data import check_split, match


class DatasetTests(unittest.TestCase):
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
        a = dict(split="train", group="raid", sha256="a")
        for b in (
            dict(split="test", group="raid", sha256="b"),
            dict(split="val", group="copy", sha256="a"),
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
