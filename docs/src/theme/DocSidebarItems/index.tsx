import {useEffect, useState, type ReactNode} from 'react';
import SidebarItems from '@theme-original/DocSidebarItems';
import type {Props} from '@theme/DocSidebarItems';
import type {PropSidebarItem} from '@docusaurus/plugin-content-docs';

function matchingTopics(items: Props['items'], query: string): PropSidebarItem[] {
  const matches: PropSidebarItem[] = [];
  for (const item of items) {
    if (item.type === 'html') continue;
    const match = item.label.toLowerCase().includes(query);
    if (item.type === 'category') {
      const children = match ? item.items : matchingTopics(item.items, query);
      if (match || children.length) matches.push({...item, items: children, collapsed: false});
    } else if (match) {
      matches.push(item);
    }
  }
  return matches;
}

function Explorer(props: Props): ReactNode {
  const [filter, setFilter] = useState('');
  useEffect(() => setFilter(''), [props.activePath]);
  const query = filter.trim().toLowerCase();
  const items = query ? matchingTopics(props.items, query) : props.items;

  return (
    <>
      <li className="topic-filter">
        <label>
          <span>Docs explorer</span>
          <input type="search" placeholder="Filter topics" value={filter}
            onChange={event => setFilter(event.currentTarget.value)}
            onKeyDown={event => {
              if (event.key === 'Escape' && filter) {
                event.stopPropagation();
                setFilter('');
              }
            }} />
        </label>
        {!items.length && <div role="status">No matching topics</div>}
      </li>
      {/* Remount the filtered tree so ancestor categories open when matches change. */}
      <SidebarItems key={query} {...props} items={items} />
    </>
  );
}

export default function DocSidebarItems(props: Props): ReactNode {
  return props.level === 1 ? <Explorer {...props} /> : <SidebarItems {...props} />;
}
