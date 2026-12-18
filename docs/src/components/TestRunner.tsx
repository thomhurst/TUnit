import type {JSX} from 'react';

/** A tiny workstation. The display echoes the parallel worker lanes in the run chapter. */
export default function TestRunner(): JSX.Element {
  return (
    <svg viewBox="0 0 600 440" aria-hidden="true" fill="none" stroke="#191923" strokeWidth="3" strokeLinejoin="round" strokeLinecap="round">
      <defs>
        <pattern id="vents" width="9" height="32" patternUnits="userSpaceOnUse">
          <rect x="2" width="4" height="32" rx="2" fill="#191923" stroke="none" />
        </pattern>
        <pattern id="scan" width="4" height="4" patternUnits="userSpaceOnUse">
          <path d="M0 1h4" stroke="#fff" strokeOpacity=".06" strokeWidth="1" />
        </pattern>
        <path id="spark" d="M0 -20Q2 -2 17 0Q2 2 0 20Q-2 2 -17 0Q-2 -2 0 -20Z" />
      </defs>
      <ellipse cx="306" cy="353" rx="254" ry="40" stroke="none" fill="currentColor" opacity=".09" />
      <g stroke="currentColor">
        <use href="#spark" x="100" y="139" fill="#ffbe3d" />
        <use href="#spark" x="514" y="86" fill="#2fd0a5" />
        <use href="#spark" transform="translate(549 125) scale(.55)" fill="currentColor" />
        <path d="M138 80l-19-16m42 3-7-22m-32 57-25-4" strokeWidth="5" />
      </g>
      {/* Loop the keyboard cable behind the case. */}
      <path d="M428 235C550 189 602 347 501 347C431 347 491 266 524 313S475 404 369 379" stroke="currentColor" strokeWidth="9" />
      <path d="M428 235C550 189 602 347 501 347C431 347 491 266 524 313S475 404 369 379" stroke="#868393" strokeWidth="3" />
      <g transform="translate(145 94) skewY(-8)">
        <rect x="16" y="255" width="280" height="23" rx="6" fill="#393843" />
        <path d="M17 0h260q10 0 19 6l39 29q10 7 10 21v218q0 16-17 16H67L7 254Z" fill="#e3dfd6" />
        <path d="M291 4l44 31q10 7 10 21v218q0 22-18 12l-44-30Z" fill="#a6a1a3" />
        <path d="M301 30l34 23v211l-34-22" stroke="#c4bfc0" />
        <g transform="translate(305 183) skewY(35)">
          <rect width="27" height="32" fill="url(#vents)" stroke="none" />
        </g>
        <rect width="300" height="260" rx="20" fill="#fff9e9" />
        <rect x="6" y="7" width="288" height="246" rx="15" fill="#ede8db" stroke="none" />
        <rect x="19" y="19" width="262" height="184" rx="19" fill="#b6b1ae" />
        <path d="M26 195l18-18 211-2 19 20" fill="#fff9e9" stroke="#fff9e9" />
        <rect x="30" y="30" width="240" height="162" rx="18" fill="#191923" />
        <rect x="36" y="36" width="228" height="150" rx="15" fill="#242631" stroke="none" />
        <g stroke="none">
          <path fill="#56f3b8" transform="translate(117 48) scale(6)" d="M0 4h2v2h2V4h2V2h2V0h2v3H8v2H6v2H4v2H2V7H0Z" />
          <text x="150" y="124" textAnchor="middle" fill="#70ffcb" fontFamily="monospace" fontSize="16" fontWeight="bold" letterSpacing="2">TESTS PASSED</text>
          {[[46, 76, 61], [90, 40, 30], [25, 64, 92]].map((widths, row) =>
            widths.map((width, col) => (
              <rect key={col} x={52 + widths.slice(0, col).reduce((a, b) => a + b, 0) + col * 6}
                y={139 + row * 12} width={width} height="7" rx="3" fill={`var(--tunit-note-${row + col + 1})`} />
            ))
          )}
          <rect x="36" y="36" width="228" height="150" rx="15" fill="url(#scan)" />
        </g>
        <rect x="22" y="216" width="30" height="30" rx="6" fill="#191923" />
        <path d="M29 225h16" stroke="#ffbe3d" strokeWidth="5" />
        <path d="M37 232v7" stroke="#2fd0a5" strokeWidth="5" />
        <text x="61" y="238" fontFamily="sans-serif" fontSize="21" fontWeight="800" fill="#191923" stroke="none">TUnit</text>
        <rect x="174" y="225" width="80" height="9" rx="4" fill="#383743" />
        <circle cx="272" cy="230" r="6" fill="#2fd0a5" />
      </g>
      {/* Keyboard */}
      <g transform="translate(123 358) skewY(-8)">
        <path d="M0 0h304l-60 59q-3 4-12 4H-62q-9 0-9-8V43Z" fill="#aba6a7" />
        <path d="M0-12h298q10 0 4 6l-62 52q-4 4-11 4H-65q-10 0-3-7l60-51Z" fill="#fff9e9" />
        <g transform="translate(8 -6) skewX(-49)" strokeWidth="2">
          {[0, 1, 2, 3].map(row => (
            <g key={row} transform={`translate(0 ${row * 13})`}>
              {Array.from({length: 12}, (_, key) => {
                const space = row === 3 && key === 3;
                if (row === 3 && key > 3 && key < 9) return null;
                return <rect key={key} x={key * 23} width={space ? 124 : 17} height="9" rx="2"
                  fill={space ? '#2fd0a5' : key === 11 && row === 2 ? '#ffbe3d' : '#d8d3ca'} />;
              })}
            </g>
          ))}
        </g>
      </g>
    </svg>
  );
}
