import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";

const read = path => readFileSync(new URL(path, import.meta.url), "utf8");
const annotationPage = read("../Pages/Annotation/Index.cshtml");
const reviewPage = read("../Pages/Review/Index.cshtml");
const annotationScript = read("../wwwroot/js/subtitle-annotator.js");
const reviewScript = read("../wwwroot/js/m7-review.js");

test("annotation and M7 review are separate pages with complete element bindings", () => {
    assert.doesNotMatch(annotationPage, /id="annotation-review-file"/u);
    assert.doesNotMatch(annotationScript, /m7-review-core|reviewQueue/u);
    assert.match(reviewPage, /src="~\/js\/m7-review\.js"/u);
    assert.match(reviewPage, /id="review-annotation-file"/u);
    for (const id of reviewScript.matchAll(/byId\("([^"]+)"\)/gu))
        assert.match(reviewPage, new RegExp(`id="${id[1]}"`, "u"), `Missing review element ${id[1]}`);
    for (const id of annotationScript.matchAll(/byId\("([^"]+)"\)/gu)) {
        if (id[1] === "annotation-filter-empty") {
            assert.match(annotationScript, /emptyRow\.id = "annotation-filter-empty"/u);
            continue;
        }
        assert.match(annotationPage, new RegExp(`id="${id[1]}"`, "u"), `Missing annotation element ${id[1]}`);
    }
});

test("M7 report import does not require a subtitle annotation", () => {
    assert.doesNotMatch(reviewScript, /if \(!project\) \{ reviewMessage\("請先載入字幕/u);
    assert.match(reviewScript, /reviewQueue = project \? linkReviewItemsToCues\(queue, project\.cues\) : queue/u);
    assert.match(reviewScript, /validateReviewQueue\(value\)/u);
    assert.match(reviewScript, /createReviewQueue\(value, caseId, hash\)/u);
});
