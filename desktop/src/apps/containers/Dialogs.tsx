import type { PithyxApp } from '@pithyx/sdk';
import { Button, Dialog, Radio, RadioGroup, TextField, cx } from '@pithyx/ui';
import { useMutation } from '@tanstack/react-query';
import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ErrorNotice } from '../../errors/ErrorNotice';
import { AppIcon } from '../../shell/AppIcon';
import { IconPhotoPlus, IconStack2, IconWorld } from '../../ui/icons';
import {
  containersCall,
  type ContainerInfo,
  type IconChoice,
  type PowerAction,
  type ProjectSummary,
} from '../sdk/containers';
import { describeProblem } from '../storage/shared';
import { toneOf } from './model';
import { ProjectTile } from './parts';
import { SYMBOLS, SYMBOL_NAMES } from './symbols';
import styles from './Containers.module.css';

const closeOn = (onClose: () => void) => (open: boolean) => {
  if (!open) {
    onClose();
  }
};

/** Removes a project and keeps its files and volumes, or deletes them after its name was typed. */
export function RemoveDialog({
  app,
  project,
  onClose,
  onRemoved,
}: {
  app: PithyxApp;
  project: ProjectSummary;
  onClose: () => void;
  onRemoved: () => void;
}) {
  const { t } = useTranslation('containers');
  const [data, setData] = useState<'keep' | 'delete'>('keep');
  const [typed, setTyped] = useState('');
  const remove = useMutation({
    mutationFn: () =>
      containersCall(app, 'internal.admin.containers.remove', { id: project.id, data }),
    onSuccess: onRemoved,
  });
  const ready = data === 'keep' || typed.trim() === project.name;
  return (
    <Dialog
      isOpen
      role="alertdialog"
      tone="danger"
      onOpenChange={closeOn(onClose)}
      title={t('remove.title', { name: project.name })}
      actions={
        <>
          <Button onPress={onClose}>{t('remove.cancel')}</Button>
          <Button
            variant="danger"
            isDisabled={!ready || remove.isPending}
            onPress={() => {
              remove.mutate();
            }}
          >
            {t(data === 'keep' ? 'remove.confirm' : 'remove.confirmDelete')}
          </Button>
        </>
      }
    >
      <div className={styles.form}>
        <p>{t('remove.intro')}</p>
        <RadioGroup
          label={t('remove.data')}
          description={t(`remove.${data}Hint`)}
          value={data}
          onChange={(value) => {
            setData(value === 'delete' ? 'delete' : 'keep');
          }}
        >
          <Radio value="keep">{t('remove.keep')}</Radio>
          <Radio value="delete">{t('remove.delete')}</Radio>
        </RadioGroup>
        {data === 'delete' && (
          <TextField
            label={t('remove.typeName', { name: project.name })}
            value={typed}
            onChange={setTyped}
            autoComplete="off"
            autoCapitalize="none"
          />
        )}
        {remove.isError && <ErrorNotice error={describeProblem(remove.error)} />}
      </div>
    </Dialog>
  );
}

/** Shows a project with a symbol, a picture or the icon of its web interface; every choice applies at once. */
export function IconDialog({
  app,
  project,
  onClose,
}: {
  app: PithyxApp;
  project: ProjectSummary;
  onClose: () => void;
}) {
  const { t } = useTranslation('containers');
  const input = useRef<HTMLInputElement>(null);
  const change = useMutation({
    mutationFn: (icon: IconChoice) =>
      containersCall(app, 'internal.admin.containers.icon', { id: project.id, icon }),
  });
  const choose = (symbol: string | null) => () => {
    change.mutate({ symbol });
  };
  const isDefault = project.icon === null;
  return (
    <Dialog
      isOpen
      size="medium"
      onOpenChange={closeOn(onClose)}
      title={t('icon.title', { name: project.name })}
      icon={<ProjectTile project={project} size={28} />}
      actions={<Button onPress={onClose}>{t('icon.close')}</Button>}
    >
      <div className={styles.form}>
        <section className={styles.group} aria-labelledby="containers-symbols">
          <h3 id="containers-symbols" className={styles.subTitle}>
            {t('icon.symbols')}
          </h3>
          <div className={styles.symbols}>
            <button
              type="button"
              className={cx(styles.symbol, isDefault && styles.chosen)}
              aria-pressed={isDefault}
              aria-label={t('icon.default')}
              title={t('icon.default')}
              onClick={choose(null)}
            >
              <AppIcon app={{ icon: IconStack2, tone: toneOf(project.id) }} size={36} />
            </button>
            {SYMBOL_NAMES.map((name) => {
              const chosen = project.icon?.symbol === name;
              return (
                <button
                  key={name}
                  type="button"
                  className={cx(styles.symbol, chosen && styles.chosen)}
                  aria-pressed={chosen}
                  aria-label={t(`icon.names.${name}`)}
                  title={t(`icon.names.${name}`)}
                  onClick={choose(name)}
                >
                  <AppIcon app={{ icon: SYMBOLS[name], tone: toneOf(project.id) }} size={36} />
                </button>
              );
            })}
          </div>
        </section>
        <section className={styles.group} aria-labelledby="containers-picture">
          <h3 id="containers-picture" className={styles.subTitle}>
            {t('icon.own')}
          </h3>
          <div className={styles.buttons}>
            <Button
              isDisabled={change.isPending}
              onPress={() => {
                input.current?.click();
              }}
            >
              <IconPhotoPlus size={18} stroke={1.75} aria-hidden />
              {t('icon.upload')}
            </Button>
            <Button
              isDisabled={change.isPending}
              onPress={() => {
                change.mutate({ fetch: true });
              }}
            >
              <IconWorld size={18} stroke={1.75} aria-hidden />
              {t('icon.fetch')}
            </Button>
          </div>
          <input
            ref={input}
            className="visually-hidden"
            type="file"
            accept="image/png,image/jpeg,image/webp,image/gif,image/svg+xml,image/x-icon,.ico"
            tabIndex={-1}
            aria-label={t('icon.upload')}
            onChange={(event) => {
              const file = event.target.files?.[0];
              event.target.value = '';
              if (file !== undefined) {
                change.mutate({ file });
              }
            }}
          />
          <p className={styles.muted}>{t('icon.fetchHint')}</p>
        </section>
        {change.isError && <ErrorNotice error={describeProblem(change.error)} />}
      </div>
    </Dialog>
  );
}

/** Asks before a container of a Store app is touched, which the box runs by itself. */
export function SystemDialog({
  container,
  action,
  onConfirm,
  onClose,
}: {
  container: ContainerInfo;
  action: PowerAction;
  onConfirm: () => void;
  onClose: () => void;
}) {
  const { t } = useTranslation('containers');
  return (
    <Dialog
      isOpen
      role="alertdialog"
      tone="danger"
      onOpenChange={closeOn(onClose)}
      title={t(`system.title.${action}`)}
      actions={
        <>
          <Button onPress={onClose}>{t('system.cancel')}</Button>
          <Button variant="danger" onPress={onConfirm}>
            {t(`power.${action}`)}
          </Button>
        </>
      }
    >
      <p>{t('system.text', { name: container.name, app: container.appId ?? '' })}</p>
    </Dialog>
  );
}
