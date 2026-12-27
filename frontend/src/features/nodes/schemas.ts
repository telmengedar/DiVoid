/**
 * Zod schemas for node write-path forms.
 *
 * These schemas validate client-side input before it is sent to the backend.
 * They are intentionally permissive (no backend-specific rules) — the backend
 * is the source of truth for business rules. Client validation is UX only.
 *
 * Design: DiVoid #225 §5.6
 * Task: DiVoid node #229
 */

import { z } from 'zod';
import type { LinkType } from '@/types/divoid';

// ─── Create node schema ───────────────────────────────────────────────────────

export const createNodeSchema = z.object({
  /**
   * Type is optional — an empty/absent type creates an untyped node.
   * The backend normalises null/""/whitespace → untyped (NodeType.Type IS NULL)
   * as of PR #148 (DiVoid #2011 / design #2014).
   */
  type: z.string(),
  access: z.number().int().optional(),
  name: z.string().min(1, 'Name is required').max(255, 'Name must be 255 characters or fewer'),
  /** Any text; an empty value leaves the status unset. */
  status: z.string().optional(),
});

export type CreateNodeFormValues = z.infer<typeof createNodeSchema>;

// ─── Edit node schema ─────────────────────────────────────────────────────────

export const editNodeSchema = z.object({
  name: z.string().min(1, 'Name is required').max(255, 'Name must be 255 characters or fewer'),
  /** Status is kept as a string (can be empty string to represent "no status"). */
  status: z.string().optional(),
  /**
   * Free-text refinement value (can be empty string to represent "unclassified").
   * No allow-list — `refinement` is an open vocabulary (DiVoid #14810); the form
   * never validates it against a closed set.
   */
  refinement: z.string().optional(),
  /** Integer mask; the form submits it only after an owner/admin edits access. */
  access: z.number().int().optional(),
});

export type EditNodeFormValues = z.infer<typeof editNodeSchema>;

// ─── Link-search schema ───────────────────────────────────────────────────────

export const linkSearchSchema = z.object({
  query: z.string().min(1, 'Enter a search term'),
});

export type LinkSearchFormValues = z.infer<typeof linkSearchSchema>;

// ─── Link-type vocabulary ─────────────────────────────────────────────────────

/**
 * The three link-direction options, in display order. Mirrors the backend
 * LinkType enum serialized by JsonStringEnumConverter. See DiVoid #7142/#7143.
 */
export const LINK_TYPE_OPTIONS: LinkType[] = ['None', 'Unidirectional', 'Bidirectional'];
