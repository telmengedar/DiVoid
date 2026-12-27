import type { ComponentPropsWithoutRef } from 'react';
import ReactMarkdown from 'react-markdown';
import remarkGfm from 'remark-gfm';
import rehypeSanitize from 'rehype-sanitize';
import { cn } from '@/lib/cn';

interface MarkdownViewProps extends Omit<ComponentPropsWithoutRef<'div'>, 'children'> {
  /** Markdown source; HTML written in it never becomes page elements. */
  content: string;
}

/**
 * Renders untrusted markdown with GitHub extensions, sanitized and in the shared text style.
 * The text colours invert with the app's theme class, not with the operating system setting.
 *
 * @param props The markdown source, plus attributes for the wrapping element.
 */
export function MarkdownView({ content, className, ...attributes }: MarkdownViewProps) {
  return (
    <div {...attributes} className={cn('prose prose-sm [.dark_&]:prose-invert max-w-none', className)}>
      <ReactMarkdown remarkPlugins={[remarkGfm]} rehypePlugins={[rehypeSanitize]}>
        {content}
      </ReactMarkdown>
    </div>
  );
}
