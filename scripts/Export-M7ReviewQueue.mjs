#!/usr/bin/env node
// Export exact M7 error intervals for local subtitle review. No media is read or uploaded.
import { createHash } from "node:crypto";
import { existsSync, mkdirSync, readFileSync, statSync, writeFileSync } from "node:fs";
import { basename, join, resolve } from "node:path";
import { createReviewQueue, linkReviewItemsToCues, reviewQueueCsv } from "../VoiceFoundry.Web/wwwroot/js/m7-review-core.mjs";
import { validateProject } from "../VoiceFoundry.Web/wwwroot/js/subtitle-annotator-core.mjs";

const [reportArgument, caseId, directoryArgument, annotationArgument] = process.argv.slice(2);
if (!reportArgument || !caseId || !directoryArgument) {
    console.error("Usage: node scripts/Export-M7ReviewQueue.mjs <m7-report.json> <case-id> <output-directory> [annotation.json]");
    process.exitCode = 2;
} else {
    try {
        const reportPath = resolve(reportArgument);
        if (statSync(reportPath).size > 20 * 1024 * 1024) throw new Error("M7 report exceeds 20 MB.");
        const source = readFileSync(reportPath);
        const sha256 = createHash("sha256").update(source).digest("hex");
        const report = JSON.parse(source.toString("utf8"));
        let queue = createReviewQueue(report, caseId, sha256);
        if (annotationArgument) {
            const annotationPath = resolve(annotationArgument);
            if (statSync(annotationPath).size > 10 * 1024 * 1024) throw new Error("Annotation exceeds 10 MB.");
            const annotation = validateProject(JSON.parse(readFileSync(annotationPath, "utf8")));
            const videoStem = annotation.videoFileName.replace(/\.[^.]+$/u, "");
            if (videoStem && videoStem.toLocaleLowerCase() !== caseId.toLocaleLowerCase())
                throw new Error("Annotation video filename does not match the M7 case ID.");
            queue = linkReviewItemsToCues(queue, annotation.cues);
            queue.videoFileName = annotation.videoFileName;
            queue.subtitleFileName = annotation.subtitleFileName;
        }
        const directory = resolve(directoryArgument);
        const stem = caseId.replace(/[^a-z0-9._-]+/gi, "-").replace(/^[-.]+|[-.]+$/g, "") || "case";
        const prefix = `${stem}-${sha256.slice(0, 12)}`;
        const jsonPath = join(directory, `${prefix}.m7-review.json`);
        const csvPath = join(directory, `${prefix}.m7-errors.csv`);
        if (existsSync(jsonPath) || existsSync(csvPath)) throw new Error("Review export already exists; choose another output directory.");
        mkdirSync(directory, { recursive: true });
        writeFileSync(jsonPath, JSON.stringify(queue, null, 2) + "\n", { encoding: "utf8", flag: "wx" });
        writeFileSync(csvPath, reviewQueueCsv(queue), { encoding: "utf8", flag: "wx" });
        console.log(JSON.stringify({ sourceReport: basename(reportPath), caseId, sha256,
            errorCount: queue.items.length, linkedErrors: queue.items.filter(item => item.cueIds.length).length,
            jsonPath, csvPath }, null, 2));
    } catch (error) {
        console.error(error.message);
        process.exitCode = 1;
    }
}
