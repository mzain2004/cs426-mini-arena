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
- [ ] Run the two-node demo and tests on the lab computers; take real screenshots and add them to `evidence/` and the slides
- [ ] Collect real feedback from at least five people, fill `docs/feedback/feedback-results.md`, then write the results into report Chapter 6
- [ ] Check the references: open the Microsoft Learn and van Steen and Tanenbaum pages, confirm the Popic DOI, set access dates; then delete the "Verification status" paragraph at the end of the report
- [ ] Both members read the code and complete the human review table in `AI_USAGE.md`
- [ ] Update `CONTRIBUTIONS.md` with what each member really does (presentation, viva, testing)
- [ ] Rehearse the demo and viva questions (speaker notes list likely ones)
- [ ] Rebuild the report PDF after edits: `scripts/build-lab-pdf.sh docs/report/technical-report.md docs/report/technical-report.pdf`
