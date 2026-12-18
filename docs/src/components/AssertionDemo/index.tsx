import {Highlight, themes} from 'prism-react-renderer';
import {useState, type CSSProperties, type JSX} from 'react';
import styles from './styles.module.css';

type Token = {types: string[]; content: string};
type TokenPropsGetter = (input: {token: Token}) => {style?: CSSProperties; className: string; children: string};

/* Underlines a line the way an editor marks a diagnostic, leaving its indentation alone. */
function FlaggedTokens({line, getTokenProps}: {line: Token[]; getTokenProps: TokenPropsGetter}): JSX.Element {
  const indent = line[0]?.content.match(/^\s*/)?.[0] ?? '';
  const tokens = line.map((token, index) => index === 0 ? {...token, content: token.content.slice(indent.length)} : token);
  return (
    <>
      {indent}
      <span className={styles.squiggle}>
        {tokens.map((token, index) => {
          const {style: _style, ...tokenProps} = getTokenProps({token});
          return <span key={index} {...tokenProps} />;
        })}
      </span>
    </>
  );
}

function Code({code, flaggedLine}: {code: string; flaggedLine?: number}): JSX.Element {
  return (
    <Highlight code={code} language="csharp" theme={themes.github}>
      {({tokens, getLineProps, getTokenProps}) => (
        <pre className={styles.code} tabIndex={0}>
          <code>
            {tokens.map((line, lineIndex) => {
              const {style: _lineStyle, ...lineProps} = getLineProps({line});
              return (
                <div key={lineIndex} data-line={lineIndex + 1} {...lineProps}>
                  {lineIndex === flaggedLine ? <FlaggedTokens line={line} getTokenProps={getTokenProps} /> : line.map((token, tokenIndex) => {
                    const {style: _tokenStyle, ...tokenProps} = getTokenProps({token});
                    return <span key={tokenIndex} {...tokenProps} />;
                  })}
                </div>
              );
            })}
          </code>
        </pre>
      )}
    </Highlight>
  );
}

/* ---------- As you type: an analyzer diagnostic, and the one-word fix. ---------- */

const greetingTest = (awaited: boolean) => `[Test]
public async Task Greets_Ada()
{
    var text = "Hello, Ada!";
    ${awaited ? 'await ' : ''}Assert.That(text)
        .Contains("Ada");
}`;

export default function AssertionDemo(): JSX.Element {
  const [awaited, setAwaited] = useState(false);
  return (
    <figure className={styles.editor}>
      <div className={styles.filename}>GreetingTests.cs</div>
      <Code flaggedLine={awaited ? undefined : 4} code={greetingTest(awaited)} />
      <figcaption className={awaited ? styles.clean : undefined}>
        <div role="status">
          {awaited ? (
            <span>No issues found.</span>
          ) : (
            <>
              <strong>TUnitAssertions0002</strong>
              Assert statements must be awaited.
            </>
          )}
        </div>
        <button type="button" onClick={() => setAwaited(!awaited)}>{awaited ? 'Remove await' : 'Add await'}</button>
      </figcaption>
    </figure>
  );
}
