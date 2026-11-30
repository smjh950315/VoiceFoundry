"""Small contract checks for the experiment's scientific and audio boundaries."""
import unittest

from short_fragment_batch import candidate, normalized_reference_cues, policies


def turn(identifier, start, end, speaker="speaker-1", overlap=False):
    return dict(id=identifier, startSeconds=start, endSeconds=end, speaker=speaker, overlap=overlap)


class ExperimentContracts(unittest.TestCase):
    def test_reference_labels_cannot_change_policy_or_model_input(self):
        turns = [turn("a", 1, 1.6), turn("b", 2.2, 4)]
        refs = [dict(id="cue", startSeconds=1, endSeconds=4, text="speech", referenceSpeakers=["target"])]
        a = candidate("case", turns, 0, refs, {}, [])
        refs[0]["referenceSpeakers"] = ["target", "other"]
        b = candidate("case", turns, 0, refs, {}, [])
        self.assertNotEqual(a["category"], b["category"])
        self.assertEqual(a["windows"], b["windows"])
        self.assertEqual(policies(a, .25), policies(b, .25))
        self.assertLessEqual(a["windows"]["m4_context"][1], turns[1]["startSeconds"])

    def test_third_speaker_in_gap_blocks_merge_even_when_endpoint_agrees(self):
        turns = [turn("a", 1, 1.6), turn("b", 2.2, 4), turn("c", 1.7, 2, "speaker-2")]
        c = candidate("case", turns, 0, [], {}, [])
        self.assertEqual(c["detected_intrusions"], ["c"])
        self.assertFalse(any(policies(c, .01).values()))

    def test_float_roundoff_is_not_real_overlap(self):
        turns = [turn("a", 1, 1.6), turn("b", 1.6 - 1e-13, 4)]
        c = candidate("case", turns, 0, [], {}, [])
        self.assertTrue(policies(c, .01)["rules_020"])
        turns[1]["startSeconds"] = 1.59
        c = candidate("case", turns, 0, [], {}, [])
        self.assertFalse(any(policies(c, .01).values()))

    def test_existing_exclusion_is_not_scored(self):
        turns = [turn("a", 1, 1.6), turn("b", 2.2, 4)]
        self.assertIsNone(candidate("case", turns, 0, [], {}, [dict(start_seconds=2, end_seconds=2.3)]))

    def test_frozen_speaker_labels_keep_simultaneous_speakers(self):
        labels = dict(transcript_segments=[dict(id="cue", start_seconds=1, end_seconds=2, text="a")],
                      speaker_turns=[dict(start_seconds=1, end_seconds=2, speaker="target"),
                                     dict(start_seconds=1.5, end_seconds=2, speaker="other"),
                                     dict(start_seconds=2, end_seconds=3, speaker="later")])
        self.assertEqual(normalized_reference_cues(labels)[0]["referenceSpeakers"], ["other", "target"])


if __name__ == "__main__":
    unittest.main()
