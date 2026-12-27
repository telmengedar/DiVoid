import { useStatusVocabulary } from './useStatusVocabulary';

/** Test probe that appears once a vocabulary declaring statuses has reached the rendered tree. */
export function VocabularyProbe() {
  const { vocabulary } = useStatusVocabulary();
  return vocabulary.isEmpty ? null : <span data-testid="vocabulary-loaded" />;
}
