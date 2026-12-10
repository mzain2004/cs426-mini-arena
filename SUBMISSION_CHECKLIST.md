# Submission checklist

Last updated: 10 December 2026. Final submission: 25 December 2026.

## Done (built and checked in the development container)

- [x] Source code, both node configs, client config, README with run instructions
- [x] Protocol specification and two-node limitations
- [x] Test plan with executed results T1–T8 (+ X1) and evidence logs (one machine, loopback)
- [x] Lab PDFs for Parts 1, 2 and 3
- [x] Technical report (about 3,300 words, seven chapters), `.md`, `.docx`, `.pdf`
- [x] 14-slide presentation with speaker notes
- [x] User feedback form and empty results table
- [x] AI usage declaration and contribution statement

## Still to do by the group (cannot be done honestly by the AI assistant)

- [ ] Merge pull request #1 into `main`
- [ ] Create tags and releases `part-1`, `part-2`, `part-3` on GitHub (the assistant's session cannot create tags)
- [x] Screenshots rendered from real cloud-run captures (`evidence/screenshots/`, labelled as not lab PC) and added to lab PDFs and the report
- [ ] Optional: repeat on a lab PC if one becomes available
- [ ] Collect real feedback (no users could be recruited; report Chapter 6 is a labelled self-evaluation; only add real responses) from at least five people, fill `docs/feedback/feedback-results.md`, then write the results into report Chapter 6
- [x] References checked by Zain (his statement, 10 Dec); verification note removed from the report
- [x] Zain's code review recorded in `AI_USAGE.md` (his statement); Ammar's entry still blank
- [ ] Ammar: complete `docs/review/ammar-review-checklist.md`, then fill his row in `AI_USAGE.md`
- [ ] Update `CONTRIBUTIONS.md` with what each member really does (presentation, viva, testing)
- [ ] Rehearse the demo and viva questions (speaker notes list likely ones)
- [ ] Rebuild the report PDF after edits: `scripts/build-lab-pdf.sh docs/report/technical-report.md docs/report/technical-report.pdf`
