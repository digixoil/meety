/** Public places for questions, ideas and reports about Meety itself (the open-source project,
 * not this server). Plain links: Meety never sends feedback or data anywhere by itself. */
const repository = 'https://github.com/russlank/meety';

export const communityLinks = {
  questions: `${repository}/discussions/categories/q-a`,
  ideas: `${repository}/discussions/categories/ideas-feedback`,
  bug: `${repository}/issues/new?template=bug_report.yml`,
  security: `${repository}/security/advisories/new`,
} as const;
