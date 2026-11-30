"""Contracts for multi-turn assembly and regular/exclusive overlap handling."""
import copy
import unittest

from short_fragment_groups import assemble, contains_pair, make_candidates, overlap_intervals, score_pairs, single_speaker_pieces


POLICY = dict(maximum_span_seconds=20, minimum_speech_seconds=1, pair_mapping_minimum_turn_coverage=.8)


def turn(identifier, start, end, speaker="a"):
    return dict(id=identifier, startSeconds=start, endSeconds=end, speaker=speaker, overlap=False)


class GroupContracts(unittest.TestCase):
    def test_three_fragments_survive_filter_after_assembly(self):
        turns = [turn("a", 0, .4), turn("b", .5, .9), turn("c", 1, 1.4)]
        groups, _ = make_candidates("case", turns, turns, [], [], "local", .2, POLICY)
        self.assertEqual(len(groups), 1)
        self.assertEqual(groups[0]["covered_local_short_turn_ids"], ["a", "b", "c"])
        self.assertAlmostEqual(groups[0]["speech_seconds"], 1.2)
        self.assertEqual((groups[0]["start_seconds"], groups[0]["end_seconds"]), (0, 1.4))

    def test_silence_does_not_satisfy_minimum_speech_duration(self):
        turns = [turn("a", 0, .3), turn("b", 1, 1.3)]
        groups, _ = make_candidates("case", turns, turns, [], [], "local", 1, POLICY)
        self.assertEqual(groups, [])

    def test_different_labels_are_diagnostic_only(self):
        turns = [turn("a", 0, .4), turn("b", .4, .8, "b"), turn("c", .8, 1.2)]
        groups, _ = make_candidates("case", turns, turns, [], [], "local", 1, POLICY)
        self.assertEqual(groups, [])
        diagnostic = assemble(single_speaker_pieces(turns, []), [], .2, ignore_speaker=True)
        self.assertEqual(len(diagnostic), 1)
        self.assertEqual(diagnostic[0]["speakers"], ["a", "b"])

    def test_exclusion_is_a_hard_barrier_even_inside_one_long_turn(self):
        turns = [turn("long", 0, 5)]
        parts = single_speaker_pieces(turns, [[2, 2.1]])
        groups = assemble(parts, [[2, 2.1]], 1)
        self.assertEqual([(g["start_seconds"], g["end_seconds"]) for g in groups], [(0, 2), (2.1, 5)])

    def test_exclusive_does_not_hide_regular_overlap(self):
        regular = [turn("a", 0, 4), turn("b", 1.5, 2, "b")]
        exclusive = [turn("e", 0, 4)]
        raw = [turn("r1", .2, .7), turn("r2", 2.2, 2.7)]
        groups, _ = make_candidates("case", exclusive, raw, [], regular,
                                    "official_exclusive_with_regular_overlap_veto", 1, POLICY)
        self.assertEqual([(g["start_seconds"], g["end_seconds"]) for g in groups], [(0, 1.5), (2, 4)])
        self.assertEqual(overlap_intervals(regular), [[1.5, 2]])

    def test_labels_do_not_enter_generation_and_pair_approval_is_not_group_approval(self):
        turns = [turn("a", 0, .5), turn("b", .5, 1), turn("c", 1, 1.5)]
        groups, _ = make_candidates("case", turns, turns, [], [], "local", 1, POLICY)
        before = copy.deepcopy(groups)
        pairs = [dict(id="yes", case_id="case", parts=turns[:2]), dict(id="no", case_id="case", parts=turns[1:])]
        result = score_pairs(groups, pairs, {"yes": {"decision": "merge"}, "no": {"decision": "keep_separate"}}, .8)
        self.assertEqual((result["positive_pairs_enclosed"], result["negative_pairs_enclosed"]), (1, 1))
        self.assertEqual(groups, before)
        self.assertEqual(groups[0]["human_review_status"], "pending")

    def test_maximum_span_and_gap_are_respected(self):
        turns = [turn("a", 0, .5), turn("b", 1.5, 12), turn("c", 12.2, 21), turn("d", 23, 25)]
        groups = assemble(single_speaker_pieces(turns, []), [], 1)
        self.assertEqual([(g["start_seconds"], g["end_seconds"]) for g in groups], [(0, 12), (12.2, 21), (23, 25)])
        self.assertFalse(contains_pair(groups[0], dict(parts=turns[1:3])))


if __name__ == "__main__":
    unittest.main()
